using InventoryApi.Data;
using InventoryApi.Dtos;
using InventoryApi.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace InventoryApi.Services;

/// <summary>
/// 叫貨單的業務邏輯（PR 2-2、2-3）：建立、修改、核准、取消、查詢。
/// </summary>
/// <remarks>
/// 分工：
/// - 狀態轉換規則在 PurchaseOrder 的方法裡（Approve、Cancel、BeginRevision），這裡只負責呼叫
/// - 核准層級的判斷邏輯在 ApprovalPolicyEvaluator；這裡負責取出規則、計算金額與本週累計
/// - 這裡負責：門市範圍、品項驗證（含最低訂購量）、樂觀鎖比對、寫入與資料庫錯誤的轉換
/// 角色限制（員工不能建單、核准）由 Controller 的 [Authorize(Roles)] 負責；
/// 「老闆能否建單」「店長能否核准這張單」屬於業務規則，在這裡判斷。
/// storeScope 的意義與其他 Service 相同：null＝老闆（不限門市），數字＝只能存取該門市。
/// </remarks>
public class PurchaseOrderService(AppDbContext db, TimeProvider clock)
{
    private const string ConcurrentEditMessage = "叫貨單剛被其他人修改，請重新整理後再試";
    private const string InvalidIngredientMessage = "叫貨單中有食材不存在或不屬於此門市";

    /// <summary>列出可見的叫貨單（新的在前、最多 take 筆），可依狀態篩選</summary>
    public Task<List<PurchaseOrder>> GetAllAsync(int? storeScope, PurchaseOrderStatus? status, int take) =>
        WithDetails(Visible(storeScope))
            .Where(o => status == null || o.Status == status)
            .AsNoTracking()
            .OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.Id)
            .Take(take)
            .ToListAsync();

    /// <summary>查詢單一叫貨單；不存在或屬於他店時回傳 null</summary>
    public Task<PurchaseOrder?> GetAsync(int id, int? storeScope) =>
        WithDetails(Visible(storeScope)).AsNoTracking().FirstOrDefaultAsync(o => o.Id == id);

    /// <summary>
    /// 建立叫貨單。單價在建單當下從食材複製過來，並依核准規則判斷核准層級後固定下來。
    /// 老闆建單（系統設定允許時）直接視為已核准：老闆本身就是核准者
    /// </summary>
    /// <param name="storeId">門市：店長傳入 Token 的門市；老闆傳入請求指定的門市（可能為 null）</param>
    public async Task<ServiceResult<PurchaseOrder>> CreateAsync(PurchaseOrderRequest req, int? storeId, int userId, bool byOwner)
    {
        // 先檢查「能不能建單」，再檢查「門市有沒有填」：系統不允許老闆建單時，直接告訴老闆，
        // 而不是先要求補上門市、補了之後才說不行
        if (byOwner && await OwnerBlockedMessageAsync() is { } blocked)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Forbidden, blocked);
        if (storeId is null)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Invalid, "老闆建立叫貨單時必須指定 storeId");
        if (!await db.Stores.AnyAsync(s => s.Id == storeId))
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Invalid, "指定的門市不存在");

        var order = new PurchaseOrder
        {
            StoreId = storeId.Value,
            Status = PurchaseOrderStatus.Pending,
            Note = NormalizeNote(req.Note),
            CreatedByUserId = userId,
            CreatedAt = Now,
            SubmittedAt = Now,
        };

        if (await ApplyLinesAsync(order, req.Lines) is { } lineError)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Invalid, lineError);

        db.PurchaseOrders.Add(order);
        if (await DecideAndSaveAsync(order, userId, byOwner) is { } failure)
            return failure;
        return await ReloadAsync(order.Id);
    }

    /// <summary>
    /// 修改叫貨單：品項整份取代，單價重新取當下的值，並重新判斷核准層級（修改等於重新送出）。
    /// 已核准的單修改後退回待核准；老闆修改則直接核准
    /// </summary>
    public async Task<ServiceResult<PurchaseOrder>> UpdateAsync(int id, PurchaseOrderUpdateRequest req,
        int? storeScope, int userId, bool byOwner)
    {
        // 先確認單據存在再檢查權限：不存在的單回 404，不能讓前端誤以為單據存在、只是沒有權限
        var order = await Visible(storeScope).Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == id);
        if (order is null)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.NotFound);
        if (byOwner && await OwnerBlockedMessageAsync() is { } blocked)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Forbidden, blocked);

        // 先檢查狀態再檢查版本：已取消的單，告訴使用者「已取消不能修改」比「被別人改過」更有幫助
        if (order.BeginRevision(userId, Now) is { } stateError)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Conflict, stateError);
        if (await HasReceiptsAsync(order.Id))
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Conflict, HasReceiptsMessage("修改"));
        if (!order.RowVersion.SequenceEqual(req.RowVersion!))
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Conflict, ConcurrentEditMessage);

        // 樂觀鎖第二道檢查：以「前端當時看到的版本」比對，擋下讀取之後、寫入之前被別人修改的情況
        var entry = db.Entry(order);
        entry.Property(o => o.RowVersion).OriginalValue = req.RowVersion!;
        // 強制更新叫貨單列，讓 WHERE RowVersion 一定執行、版本號一定前進（與 ProductService.UpdateAsync 相同）。
        // 不能只靠 UpdatedAt 會改變：同一時間點、同一人、只改品項時，叫貨單列沒有任何變動，
        // EF Core 只會寫品項，老闆拿舊版本號仍能核准到新數量（PurchaseOrderServiceTests 重現了這個情況）
        entry.Property(o => o.UpdatedAt).IsModified = true;
        order.Note = NormalizeNote(req.Note);

        if (await ApplyLinesAsync(order, req.Lines) is { } lineError)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Invalid, lineError);

        if (await DecideAndSaveAsync(order, userId, byOwner) is { } failure)
            return failure;
        return await ReloadAsync(order.Id);
    }

    /// <summary>
    /// 核准：必須帶檢視時的版本號，核准的就是自己看到的內容。
    /// 店長只能核准「規則內」（核准層級為 Manager）的單；老闆可以核准所有的單。
    /// 核准時重新檢查「強制最低訂購量」：總部可能在建單之後才改成強制，核准後就會送給供應商
    /// </summary>
    public async Task<ServiceResult<PurchaseOrder>> ApproveAsync(int id, byte[] rowVersion, int? storeScope, int userId, bool byOwner)
    {
        var order = await Visible(storeScope)
            .Include(o => o.Lines).ThenInclude(l => l.Ingredient)
            .FirstOrDefaultAsync(o => o.Id == id);
        if (order is null)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.NotFound);

        // 所有檢查都在核准之前完成，檢查不過時，單據在記憶體裡也維持原狀（不會留下「已核准」的半成品）
        if (order.CheckCanApprove() is { } stateError)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Conflict, stateError);
        if (!order.RowVersion.SequenceEqual(rowVersion))
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Conflict,
                "叫貨單在您檢視之後已被修改，請重新檢視內容後再核准");

        // 超出規則的單只有老闆能核准；把建單時記錄的理由告訴店長，店長才知道要找老闆、或怎麼調整
        if (!byOwner && order.ApprovalLevel == ApprovalLevel.Owner)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Forbidden, $"這張叫貨單需要老闆核准：{order.ApprovalReason}");

        // 回 409（而不是建單時的 400）：請求本身沒有錯，是「單據目前的內容」不符合總部後來改變的規則
        var belowMinimum = EnforcedMinimumViolations(order.Lines.Select(l => (l.Ingredient!, l.OrderedQty)));
        if (belowMinimum.Count > 0)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Conflict,
                "以下品項低於總部規定的最低訂購量，請店長修改後再核准：" + string.Join("；", belowMinimum));

        order.Approve(userId, byOwner ? Auth.Roles.Owner : Auth.Roles.Manager, Now);   // 上面已確認狀態是待核准
        db.Entry(order).Property(o => o.RowVersion).OriginalValue = rowVersion;
        if (await TrySaveAsync() is { } failure)
            return failure;
        return await ReloadAsync(order.Id);
    }

    /// <summary>
    /// 取消：不要求版本號（不論內容是什麼都可以取消）。
    /// 讀取到寫入之間若被別人改了狀態（例如剛好被核准），仍由讀取時的版本號擋下並回 409
    /// </summary>
    public async Task<ServiceResult<PurchaseOrder>> CancelAsync(int id, string? reason, int? storeScope, int userId)
    {
        var order = await Visible(storeScope).FirstOrDefaultAsync(o => o.Id == id);
        if (order is null)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.NotFound);

        if (order.Cancel(userId, Now, NormalizeNote(reason)) is { } stateError)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Conflict, stateError);
        if (await HasReceiptsAsync(order.Id))
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Conflict, HasReceiptsMessage("取消"));

        if (await TrySaveAsync() is { } failure)
            return failure;
        return await ReloadAsync(order.Id);
    }

    /// <summary>
    /// 短收結案（PR 2-4）：供應商確定不會再送，未到的數量不再視為在途。結案是永久的，之後不能再收貨。
    /// 與取消相同，不要求版本號；讀取到寫入之間若剛好有人收貨，仍由讀取時的版本號擋下並回 409。
    /// 老闆不受「老闆可以建單」設定限制：結案與取消一樣是管理決策（老闆一直都能取消），
    /// 這個設定只限制老闆參與日常的叫貨與收貨
    /// </summary>
    public async Task<ServiceResult<PurchaseOrder>> CloseAsync(int id, string reason, int? storeScope, int userId)
    {
        var order = await Visible(storeScope).FirstOrDefaultAsync(o => o.Id == id);
        if (order is null)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.NotFound);

        // 已核准、一項都還沒收過（也沒有拒收紀錄）：這是「整批不要了」，應該取消；
        // 結案代表「收過一部分（或整批拒收），剩下的不會再來」，兩者在報表上要分得出來
        if (order.Status == PurchaseOrderStatus.Approved && !await HasReceiptsAsync(order.Id))
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Conflict, "這張叫貨單還沒有任何收貨紀錄，請改用取消");
        if (order.Close(userId, Now, reason.Trim()) is { } stateError)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Conflict, stateError);

        if (await TrySaveAsync() is { } failure)
            return failure;
        return await ReloadAsync(order.Id);
    }

    // ---------- 內部方法 ----------

    /// <summary>
    /// 這張單有沒有收貨紀錄（PR 2-4）。通常收過貨的單狀態會是「部分到貨」以上，狀態轉換就會擋下修改與取消；
    /// 但整批拒收時什麼都沒入庫，狀態仍是「已核准」，要另外檢查：收貨紀錄指向這張單的品項，修改或取消後稽核就對不起來。
    /// 讀取到寫入之間剛好有人收貨的情況，由版本號擋下（收貨一定會更新叫貨單這一列）
    /// </summary>
    private Task<bool> HasReceiptsAsync(int orderId) => db.GoodsReceipts.AnyAsync(r => r.PurchaseOrderId == orderId);

    private static string HasReceiptsMessage(string action) =>
        $"這張叫貨單已有收貨紀錄，不能{action}；供應商不再送貨時請改為結案";

    private DateTime Now => clock.GetUtcNow().UtcDateTime;   // 透過 TimeProvider 取得時間，測試時可替換

    /// <summary>系統設定不允許老闆建單時（大型連鎖模式）回傳原因；允許時回傳 null</summary>
    private async Task<string?> OwnerBlockedMessageAsync()
    {
        // 設定那一筆萬一不存在（例如被誤刪），採用模型的預設值，而不是讓每次建單都變成 500
        var setting = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Id == SystemSetting.SingletonId)
                      ?? new SystemSetting();
        return setting.OwnerCanCreatePurchaseOrders ? null : "系統設定為「老闆不建立叫貨單」，請由店長建立或修改";
    }

    /// <summary>
    /// 判斷核准層級並寫入；成功回傳 null。
    /// </summary>
    /// <remarks>
    /// 店長送出時，以門市鎖包住「計算本週累計 → 判斷 → 寫入」：同一家門市的其他叫貨單要等這張寫入後才能判斷，
    /// 否則同時送出的幾張單會讀到相同的累計，一起繞過每週上限（ApprovalPolicyTests 以同時送出重現過）。
    /// 老闆送出時直接核准，不需要計算累計，也就不需要加鎖。
    /// </remarks>
    private async Task<ServiceResult<PurchaseOrder>?> DecideAndSaveAsync(PurchaseOrder order, int userId, bool byOwner)
    {
        IDbContextTransaction? transaction;
        try
        {
            transaction = byOwner ? null : await StoreLock.BeginAsync(db, StoreLock.ApprovalOperation, [order.StoreId]);
        }
        catch (StoreBusyException ex)
        {
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Busy, ex.Message);   // 503，而不是未處理的 500
        }
        await using var _ = transaction;

        await DecideApprovalAsync(order, userId, byOwner);
        if (await TrySaveAsync() is { } failure)
            return failure;   // 交易在離開時自動回滾並解鎖

        if (transaction is not null)
            await transaction.CommitAsync();
        return null;
    }

    /// <summary>
    /// 判斷核准層級，結果固定在單據上（設計文件 3.2）。
    /// 老闆建立或修改：直接核准（老闆本身就是核准者，多按一次沒有控管意義）。
    /// 店長建立或修改：依當天有效的規則判斷，可能是「店長可以自行核准」或「需要老闆核准」
    /// </summary>
    private async Task DecideApprovalAsync(PurchaseOrder order, int userId, bool byOwner)
    {
        var policies = await db.ApprovalPolicies.AsNoTracking().Where(p => p.StoreId == order.StoreId).ToListAsync();
        var policy = ApprovalPolicyEvaluator.FindEffective(policies, TaipeiCalendar.ToTaipeiDate(Now));

        // 超收容差在送出時固定到單上（PR 2-4；業界做法：Oracle 在建立叫貨單時帶入容差），老闆建的單也一樣。
        // 沒有規則時為 0：不允許超收
        order.OverReceiptTolerancePercent = policy?.OverReceiptTolerancePercent ?? 0;
        // 單張上限也固定到單上（PR 2-5b）：拆單標記用送出當時的上限判斷，規則之後被修改也不受影響。
        // 老闆的單不套用規則（與 AppliedPolicyId 相同），所以是 null
        order.ApprovalMaxOrderAmount = byOwner ? null : policy?.MaxOrderAmount;

        if (byOwner)
        {
            order.ApprovalLevel = ApprovalLevel.Owner;
            order.AppliedPolicyId = null;
            order.ApprovalReason = "老闆建立或修改，直接核准";
            order.Approve(userId, Auth.Roles.Owner, Now);   // 新單或 BeginRevision 之後，狀態一定是待核准
            return;
        }

        // 用精確金額判斷，不用四捨五入後的顯示金額（RoundMoney）
        var amount = order.Lines.Sum(l => l.OrderedQty * l.UnitCost);
        var weekly = policy?.MaxWeeklyAmount is null ? 0m : await WeeklyManagerAmountAsync(order.StoreId, order.Id);

        var decision = ApprovalPolicyEvaluator.Evaluate(policy, amount, weekly,
            hasZeroCostLine: order.Lines.Any(l => l.UnitCost == 0));
        order.ApprovalLevel = decision.Level;
        order.AppliedPolicyId = decision.PolicyId;
        order.ApprovalReason = decision.Reason;
    }

    /// <summary>
    /// 本週（台灣時間週一到週日）這家門市「店長可以自行核准」、未取消的其他單據金額合計（防拆單）。
    /// </summary>
    /// <remarks>
    /// - **包含還沒核准的單**：若只算已核准的，店長可以先一次建好幾張小單，每張建立時累計都是 0，全部判定為店長可核准
    /// - 以「**最後送出時間**」（SubmittedAt：建立或最後一次修改的時間）歸週：核准層級是在送出時判斷的，
    ///   若用建單時間，店長可以在週日建幾張小單、週一再改大，修改時其他單都算在上週，累計永遠是 0
    /// - 這個查詢在門市鎖裡執行，所以用 (StoreId, SubmittedAt) 索引查詢範圍，不掃描整個門市的歷史單據
    /// - 修改單據時排除這張單本身（excludeOrderId），避免重複計算
    /// - **短收結案的單只算實收的金額**（PR 2-4）：沒送來的部分永遠不會到貨，不應該佔用店長的每週額度；
    ///   每項最多算到叫貨量（容差內的超收不算），結案只會讓累計變低，不會變高
    /// </remarks>
    private Task<decimal> WeeklyManagerAmountAsync(int storeId, int excludeOrderId)
    {
        var (weekStart, weekEnd) = TaipeiCalendar.WeekRangeUtc(Now);
        return db.PurchaseOrders
            .Where(o => o.StoreId == storeId && o.Id != excludeOrderId
                        && o.ApprovalLevel == ApprovalLevel.Manager
                        && o.Status != PurchaseOrderStatus.Cancelled
                        && o.SubmittedAt >= weekStart && o.SubmittedAt < weekEnd)
            .SelectMany(o => o.Lines, (o, l) => o.Status == PurchaseOrderStatus.Closed && l.ReceivedQty < l.OrderedQty
                ? l.ReceivedQty * l.UnitCost
                : l.OrderedQty * l.UnitCost)
            .SumAsync();
    }

    /// <summary>
    /// 驗證並寫入品項；不合法時回傳原因。規則：
    /// 至少一項、沒有空白項目、同一食材不重複、食材必須屬於這家門市、
    /// 設為「強制」的食材不得低於最低訂購量（「只提醒」的食材照樣建立，提醒顯示在回應的 warnings）
    /// </summary>
    private async Task<string?> ApplyLinesAsync(PurchaseOrder order, List<PurchaseOrderLineRequest> lines)
    {
        if (lines.Count == 0)
            return "叫貨單至少需要一個品項";
        // JSON 中的 null 項目：[MinLength(1)] 會把它算成一項，模型驗證也不會檢查集合裡的 null
        if (lines.Any(l => l is null))
            return "叫貨單中有空白的品項";

        var ids = lines.Select(l => l.IngredientId).ToList();
        if (ids.Distinct().Count() != ids.Count)
            return "叫貨單中同一食材只能出現一次";

        // 他店食材與不存在的食材回傳同一個訊息，不透露其他門市有哪些食材
        var ingredients = await db.Ingredients
            .Where(i => ids.Contains(i.Id) && i.StoreId == order.StoreId)
            .ToDictionaryAsync(i => i.Id);
        if (ingredients.Count != ids.Count)
            return InvalidIngredientMessage;

        var belowMinimum = EnforcedMinimumViolations(lines.Select(l => (ingredients[l.IngredientId], l.Quantity)));
        if (belowMinimum.Count > 0)
            return "以下品項低於最低訂購量，供應商不會接單：" + string.Join("；", belowMinimum);

        SyncLines(order, lines, ingredients);
        return null;
    }

    /// <summary>
    /// 違反「強制最低訂購量」的品項說明（建單、修改、核准共用同一條規則）。
    /// 列出所有違反的品項，而不是遇到第一個就停（與出餐列出所有不足項目相同）
    /// </summary>
    private static List<string> EnforcedMinimumViolations(IEnumerable<(Ingredient Ingredient, decimal Quantity)> lines) =>
        lines
            .Where(x => x.Ingredient.EnforceMinOrderQty && x.Quantity < x.Ingredient.MinOrderQty)
            .Select(x => $"{x.Ingredient.Name} 叫貨 {x.Quantity:0.##}{x.Ingredient.Unit}，" +
                         $"低於供應商最低訂購量 {x.Ingredient.MinOrderQty:0.##}{x.Ingredient.Unit}")
            .ToList();

    /// <summary>
    /// 把品項同步成請求的內容（與商品配方相同的做法）：保留的食材更新數量與單價，移除的刪除，新的加入。
    /// 不用「全部刪除再全部新增」，避免同一食材的刪除與新增撞上 (PurchaseOrderId, IngredientId) 唯一索引
    /// </summary>
    private static void SyncLines(PurchaseOrder order, List<PurchaseOrderLineRequest> lines,
        Dictionary<int, Ingredient> ingredients)
    {
        var wanted = lines.ToDictionary(l => l.IngredientId, l => l.Quantity);

        order.Lines.RemoveAll(l => !wanted.ContainsKey(l.IngredientId));   // 從集合移除 → EF Core 刪除該列
        foreach (var line in order.Lines)
        {
            line.OrderedQty = wanted[line.IngredientId];
            line.UnitCost = ingredients[line.IngredientId].UnitCost;          // 修改等於重新送出，單價取當下的值
        }

        var existing = order.Lines.Select(l => l.IngredientId).ToHashSet();
        order.Lines.AddRange(wanted
            .Where(w => !existing.Contains(w.Key))
            .Select(w => new PurchaseOrderLine
            {
                IngredientId = w.Key,
                OrderedQty = w.Value,
                UnitCost = ingredients[w.Key].UnitCost,
            }));
    }

    /// <summary>
    /// 寫入資料庫；成功回傳 null，失敗回傳對應的業務結果（與 ProductService.TrySaveAsync 相同的做法）。
    /// 只攔截「先檢查、再寫入」之間被別人搶先的情況；其他錯誤（逾時、死結）照常往外拋並留下紀錄
    /// </summary>
    private async Task<ServiceResult<PurchaseOrder>?> TrySaveAsync()
    {
        try
        {
            await db.SaveChangesAsync();
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            // 預期更新 1 筆，實際影響 0 筆：讀取之後，叫貨單被別人修改了（叫貨單沒有刪除功能，不會是被刪除）
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Conflict, ConcurrentEditMessage);
        }
        catch (DbUpdateException ex) when (ex.IsViolationOf(AppDbContext.FkPurchaseOrderLineIngredient))
        {
            // 品項檢查通過後，用到的食材剛好被刪除
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Invalid, InvalidIngredientMessage);
        }
        catch (DbUpdateException ex) when (ex.IsViolationOf(AppDbContext.UxPurchaseOrderLineIngredient))
        {
            // 兩人同時修改同一張單，並加入了同一種食材
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Conflict, ConcurrentEditMessage);
        }
    }

    /// <summary>寫入後重新查詢（載入食材名稱與操作者帳號給回應使用）</summary>
    private async Task<ServiceResult<PurchaseOrder>> ReloadAsync(int orderId) =>
        await GetAsync(orderId, storeScope: null) is { } order
            ? ServiceResult<PurchaseOrder>.Ok(order)
            : ServiceResult<PurchaseOrder>.Fail(ResultStatus.NotFound);

    /// <summary>空白備註存成 null，前後空白去掉</summary>
    private static string? NormalizeNote(string? note) => string.IsNullOrWhiteSpace(note) ? null : note.Trim();

    /// <summary>目前使用者「看得到」的叫貨單：老闆看全部，其他人只看自己門市</summary>
    private IQueryable<PurchaseOrder> Visible(int? storeScope) =>
        storeScope is null ? db.PurchaseOrders : db.PurchaseOrders.Where(o => o.StoreId == storeScope);

    private static IQueryable<PurchaseOrder> WithDetails(IQueryable<PurchaseOrder> query) =>
        query.Include(o => o.Lines).ThenInclude(l => l.Ingredient)
            .Include(o => o.CreatedBy).Include(o => o.UpdatedBy)
            .Include(o => o.ApprovedBy).Include(o => o.CancelledBy).Include(o => o.ClosedBy);
}
