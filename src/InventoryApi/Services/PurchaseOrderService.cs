using InventoryApi.Data;
using InventoryApi.Dtos;
using InventoryApi.Models;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Services;

/// <summary>
/// 叫貨單的業務邏輯（PR 2-2）：建立、修改、核准、取消、查詢。
/// </summary>
/// <remarks>
/// 分工：
/// - 狀態轉換規則在 PurchaseOrder 的方法裡（Approve、Cancel、BeginRevision），這裡只負責呼叫
/// - 這裡負責：門市範圍、品項驗證（含最低訂購量）、樂觀鎖比對、寫入與資料庫錯誤的轉換
/// 角色限制（誰能建單、誰能核准）由 Controller 的 [Authorize(Roles)] 負責。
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

    /// <summary>建立叫貨單（店長）。單價在建單當下從食材複製過來</summary>
    public async Task<ServiceResult<PurchaseOrder>> CreateAsync(PurchaseOrderRequest req, int storeId, int userId)
    {
        var order = new PurchaseOrder
        {
            StoreId = storeId,
            Status = PurchaseOrderStatus.Pending,
            Note = NormalizeNote(req.Note),
            CreatedByUserId = userId,
            CreatedAt = Now,
        };

        if (await ApplyLinesAsync(order, req.Lines) is { } lineError)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Invalid, lineError);

        db.PurchaseOrders.Add(order);
        if (await TrySaveAsync() is { } failure)
            return failure;
        return await ReloadAsync(order.Id);
    }

    /// <summary>
    /// 修改叫貨單（店長）：品項整份取代，單價重新取當下的值。已核准的單修改後退回待核准
    /// </summary>
    public async Task<ServiceResult<PurchaseOrder>> UpdateAsync(int id, PurchaseOrderUpdateRequest req, int storeId, int userId)
    {
        var order = await Visible(storeId).Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == id);
        if (order is null)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.NotFound);

        // 先檢查狀態再檢查版本：已取消的單，告訴使用者「已取消不能修改」比「被別人改過」更有幫助
        if (order.BeginRevision(userId, Now) is { } stateError)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Conflict, stateError);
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

        if (await TrySaveAsync() is { } failure)
            return failure;
        return await ReloadAsync(order.Id);
    }

    /// <summary>
    /// 核准：必須帶檢視時的版本號，核准的就是自己看到的內容。
    /// 核准時重新檢查「強制最低訂購量」：總部可能在建單之後才改成強制，核准後就會送給供應商
    /// </summary>
    public async Task<ServiceResult<PurchaseOrder>> ApproveAsync(int id, byte[] rowVersion, int? storeScope, int userId)
    {
        var order = await Visible(storeScope)
            .Include(o => o.Lines).ThenInclude(l => l.Ingredient)
            .FirstOrDefaultAsync(o => o.Id == id);
        if (order is null)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.NotFound);

        if (order.Approve(userId, Now) is { } stateError)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Conflict, stateError);
        if (!order.RowVersion.SequenceEqual(rowVersion))
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Conflict,
                "叫貨單在您檢視之後已被修改，請重新檢視內容後再核准");

        // 回 409（而不是建單時的 400）：請求本身沒有錯，是「單據目前的內容」不符合總部後來改變的規則
        var belowMinimum = EnforcedMinimumViolations(order.Lines.Select(l => (l.Ingredient!, l.OrderedQty)));
        if (belowMinimum.Count > 0)
            return ServiceResult<PurchaseOrder>.Fail(ResultStatus.Conflict,
                "以下品項低於總部規定的最低訂購量，請店長修改後再核准：" + string.Join("；", belowMinimum));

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

        if (await TrySaveAsync() is { } failure)
            return failure;
        return await ReloadAsync(order.Id);
    }

    // ---------- 內部方法 ----------

    private DateTime Now => clock.GetUtcNow().UtcDateTime;   // 透過 TimeProvider 取得時間，測試時可替換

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
            .Include(o => o.ApprovedBy).Include(o => o.CancelledBy);
}
