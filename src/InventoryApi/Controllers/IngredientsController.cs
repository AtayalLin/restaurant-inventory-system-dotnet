using InventoryApi.Auth;
using InventoryApi.Data;
using InventoryApi.Dtos;
using InventoryApi.Models;
using InventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Controllers;

/// <summary>
/// 食材 CRUD API，路由為 /api/ingredients。
/// 權限：所有登入者可查詢自己門市的食材；新增、修改、刪除限老闆與店長。
/// 跨門市存取一律回 404（而非 403），不讓其他門市的人得知該筆資料是否存在。
/// 供應商條件（單價、最低訂購量、是否強制）：只有老闆能設定（見 HeadquartersFieldViolation）；員工看不到單價（見 CurrentUserExtensions.CanSeeCosts）。
/// 庫存標準量（安全庫存、最大庫存量）由門市維護，修改時留紀錄；回應附上今天有效的標準量與建議叫貨量（PR 2-3b）。
/// </summary>
[ApiController]                   // 自動驗證 DTO，失敗時回傳 400 ProblemDetails
[Route("api/[controller]")]
[Authorize]                       // 全域已預設要求登入，這裡明確標示方便閱讀
public class IngredientsController(AppDbContext db, StockLevelService stockLevels, TimeProvider clock) : ControllerBase   // 由 DI 注入
{
    // GET /api/ingredients：列出目前使用者可見的食材（AsNoTracking：唯讀查詢，不追蹤變更，效能較好）
    [HttpGet]
    public async Task<List<IngredientResponse>> GetAll()
    {
        var ingredients = await VisibleIngredients().AsNoTracking().OrderBy(i => i.Id).ToListAsync();
        return await ToResponsesAsync(ingredients);
    }

    // GET /api/ingredients/1：查詢單一食材
    [HttpGet("{id:int}")]
    public async Task<ActionResult<IngredientResponse>> GetById(int id)
    {
        var ingredient = await VisibleIngredients().AsNoTracking().FirstOrDefaultAsync(i => i.Id == id);
        return ingredient is null ? NotFound() : await ToResponseAsync(ingredient);
    }

    // POST /api/ingredients：新增食材
    [HttpPost]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public async Task<ActionResult<IngredientResponse>> Create(IngredientRequest req)
    {
        // 新食材的單價從 0、是否強制從 false 開始；店長送其他值 → 403
        if (HeadquartersFieldViolation(req, existing: null) is { } createViolation)
            return Problem(statusCode: 403, title: createViolation);

        // 店長：一律使用 Token 裡的門市，忽略請求中的 storeId（防止偽造）
        // 老闆：管理多家門市，必須在請求中指定要新增到哪一家
        var storeId = User.GetStoreScope() ?? req.StoreId;
        if (storeId is null)
            return Problem(statusCode: 400, title: "老闆新增食材時必須指定 storeId");
        if (!await db.Stores.AnyAsync(s => s.Id == storeId))
            return Problem(statusCode: 400, title: "指定的門市不存在");

        // 先檢查同門市內名稱是否重複，回傳清楚的 409，而不是讓資料庫唯一索引拋出 500
        if (await db.Ingredients.AnyAsync(i => i.StoreId == storeId && i.Name == req.Name.Trim()))
            return Problem(statusCode: 409, title: DuplicateNameMessage);

        var ingredient = new Ingredient { StoreId = storeId.Value };
        req.ApplyTo(ingredient);
        if (StockLevelViolation(ingredient) is { } invalidLevel)
            return Problem(statusCode: 400, title: invalidLevel);
        // 回應要附上的標準量在寫入「之前」算好：查詢失敗時什麼都還沒寫入，前端重送是安全的
        // （寫入之後才查，查詢失敗會回 500，食材卻已經建立，重送就變成「名稱已存在」）
        var level = await stockLevels.GetSnapshotAsync(ingredient);
        db.Ingredients.Add(ingredient);
        stockLevels.LogIngredientCreated(ingredient, User.GetUserId());   // 初始值也留紀錄，與食材在同一次 SaveChanges 寫入

        // 食材與期初庫存的異動紀錄在同一個交易：異動紀錄要用到食材的 Id，必須等食材寫入後才知道
        await using var transaction = await db.Database.BeginTransactionAsync();
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex.IsViolationOf(AppDbContext.UxIngredientStoreName))
        {
            // 第二道防線：檢查之後、寫入之前，剛好有人新增了同名食材
            return Problem(statusCode: 409, title: DuplicateNameMessage);
        }
        // 期初庫存也寫一筆調整紀錄（PR 2-5）：食材消耗報表的「進貨 − 用量 ＋ 調整」在建立當天也等於庫存變化
        if (ingredient.Stock != 0)
        {
            db.StockLogs.Add(AdjustmentLog(ingredient.Id, ingredient.Stock, ingredient.UnitCost, "建立食材時的期初庫存"));
            await db.SaveChangesAsync();
        }
        await transaction.CommitAsync();

        // 201 Created，並在 Location 標頭附上新資源的網址
        return CreatedAtAction(nameof(GetById), new { id = ingredient.Id }, await ToResponseAsync(ingredient, level));
    }

    // PUT /api/ingredients/1：修改食材（含樂觀鎖檢查）
    [HttpPut("{id:int}")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public async Task<ActionResult<IngredientResponse>> Update(int id, IngredientRequest req)
    {
        if (req.RowVersion is null)
            return Problem(statusCode: 400, title: "修改時必須提供 rowVersion");

        var ingredient = await VisibleIngredients().FirstOrDefaultAsync(i => i.Id == id);
        if (ingredient is null) return NotFound();

        // 第一道檢查：前端送來的版本和資料庫目前的版本不同，代表資料已被別人改過。
        // 少了這段時，若送來的值與現有資料完全相同，EF Core 會判斷「沒有變更」而不送出 UPDATE，
        // 樂觀鎖的 WHERE 條件也就不會執行，過期的請求反而會回 200。
        if (!ingredient.RowVersion.SequenceEqual(req.RowVersion))
            return Problem(statusCode: 409, title: "資料已被其他人修改，請重新整理後再試");

        if (HeadquartersFieldViolation(req, ingredient) is { } updateViolation)
            return Problem(statusCode: 403, title: updateViolation);

        // 單位建立後不可修改（老闆也一樣）：例如 g 改成 kg，既有的庫存數字、配方用量與單價的意義
        // 會全部悄悄改變，而且店長能藉此讓叫貨金額看起來變小。要換單位請新增一個食材
        if (req.Unit.Trim() != ingredient.Unit)
            return Problem(statusCode: 422, title: "食材單位建立後不可修改，如需更換單位請新增食材");

        // 改名時也要檢查同門市名稱是否重複（排除自己），否則會撞上唯一索引變成 500
        if (await db.Ingredients.AnyAsync(i => i.StoreId == ingredient.StoreId && i.Name == req.Name.Trim() && i.Id != id))
            return Problem(statusCode: 409, title: DuplicateNameMessage);

        // 第二道檢查：把「前端當時看到的版本」設為原始值；
        // SaveChanges 時 EF Core 會產生 UPDATE … WHERE Id = @id AND RowVersion = @原始值，
        // 擋下「讀取之後、寫入之前」剛好被別人改掉的情況
        db.Entry(ingredient).Property(i => i.RowVersion).OriginalValue = req.RowVersion;
        var (oldSafetyStock, oldMaxStockQty, oldStock, oldUnitCost) =
            (ingredient.SafetyStock, ingredient.MaxStockQty, ingredient.Stock, ingredient.UnitCost);
        req.ApplyTo(ingredient);   // ApplyTo 不會修改 StoreId：食材不能透過修改搬到別家門市

        // 沒帶最大庫存量時保留原值，所以要在套用之後才檢查（例如只調高安全庫存，超過了原本的最大庫存量）
        if (StockLevelViolation(ingredient) is { } invalidLevel)
            return Problem(statusCode: 400, title: invalidLevel);
        // 標準量有變動時留紀錄，和食材的修改在同一次 SaveChanges 寫入
        stockLevels.LogIngredientChange(ingredient, oldSafetyStock, oldMaxStockQty, User.GetUserId());
        // 手動調整庫存（例如修正輸入錯誤）也寫一筆異動紀錄（PR 2-5）：食材消耗報表的「進貨 − 用量 ＋ 調整」才等於庫存變化，
        // 帳上看得出「少了 300g 是手動調整的」
        // 單價用調整「之前」的值：同一次修改同時改了單價時，調整的是原本單價下的庫存
        if (ingredient.Stock != oldStock)
        {
            // 盤點進行中（PR 2-11）不能手動調整庫存：確認盤點時是「目前庫存 ＋（盤點數量 − 輸入時的系統數量）」，
            // 輸入之後再手動改成盤點數量，差異會被算兩次（例如 100 → 盤到 80，手動改成 80，確認後變 60）。
            // 盤點的差異請由確認盤點調整；數錯了請退回重盤或取消盤點
            // （只擋「已經在盤點單上」的食材：檢查與寫入之間剛好開始盤點，也要等有人實際數完才會產生快照，中間隔著人工操作）
            if ((await InventoryCountService.OpenCountStatusesAsync(db, [id])).Count > 0)
                return Problem(statusCode: 409, title: "這項食材正在盤點，不能手動調整庫存；差異會在確認盤點時調整，數錯了請退回重盤或取消盤點");
            // 開啟盤點管控（盤點與確認分開，或差異門檻大於 0；大型連鎖預設）時，店長不能手動調整庫存，只能透過盤點：
            // 否則店長可以取消超過門檻的盤點、再手動改成盤點數量，老闆沒經手，差異也不會記成「盤點差異」
            if (User.GetStoreScope() is not null)
            {
                var settings = await db.GetSystemSettingAsync();
                if (settings.RequireSeparateCountConfirmer || settings.CountVarianceApprovalPercent > 0)
                    return Problem(statusCode: 403, title: "已開啟盤點管控：庫存請透過盤點調整（差異超過門檻由老闆確認），店長不能手動修改庫存");
            }
            db.StockLogs.Add(AdjustmentLog(ingredient.Id, ingredient.Stock - oldStock, oldUnitCost, "手動調整庫存"));
        }
        var level = await stockLevels.GetSnapshotAsync(ingredient);   // 與新增相同：寫入之前算好

        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            // 影響 0 筆：代表這段期間資料已被別人修改
            return Problem(statusCode: 409, title: "資料已被其他人修改，請重新整理後再試");
        }
        catch (DbUpdateException ex) when (ex.IsViolationOf(AppDbContext.UxIngredientStoreName))
        {
            // 第二道防線：名稱檢查之後，剛好有人把別的食材改成（或新增為）同一個名稱
            return Problem(statusCode: 409, title: DuplicateNameMessage);
        }

        return await ToResponseAsync(ingredient, level);
    }

    // DELETE /api/ingredients/1：刪除食材（配方使用中則拒絕）
    [HttpDelete("{id:int}")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public async Task<IActionResult> Delete(int id)
    {
        var ingredient = await VisibleIngredients().FirstOrDefaultAsync(i => i.Id == id);
        if (ingredient is null) return NotFound();

        // 總部管理的食材，店長不能刪除：否則店長可以「刪掉再用同名重建」，新食材不強制、單價為 0，總部的設定就全部失效
        if (User.GetStoreScope() is not null && IsHeadquartersManaged(ingredient))
            return Problem(statusCode: 403, title: "此食材由總部管理（已設定單價或強制最低訂購量），只有總部可以刪除");

        // 程式先擋一次，回傳清楚的訊息；資料庫的 RESTRICT 是第二道防線
        const string usedByRecipe = "此食材仍被商品配方使用，無法刪除";
        const string usedByPurchaseOrder = "此食材已用於叫貨單，無法刪除";
        const string usedByCampaign = "此食材已用於庫存活動，請先從活動中移除（或刪除已結束的活動）";
        const string usedByCount = "此食材在進行中或已完成的盤點單上，或在已取消的盤點單上輸入過數量；盤點單是紀錄，必須保留，因此無法刪除";
        const string hasStockLogs = "此食材已有出餐、進貨或損耗紀錄，刪除後報表會缺少它的歷史資料，因此無法刪除；" +
                                    "如果不再使用，可以把安全庫存設為 0，就不會出現在低庫存清單";
        if (await db.RecipeItems.AnyAsync(r => r.IngredientId == id))
            return Problem(statusCode: 409, title: usedByRecipe);
        // 叫貨單（包含已取消的）是採購紀錄，必須保留；刪掉食材會讓單據上出現不存在的品項
        if (await db.PurchaseOrderLines.AnyAsync(l => l.IngredientId == id))
            return Problem(statusCode: 409, title: usedByPurchaseOrder);
        if (await db.StockLevelCampaignItems.AnyAsync(i => i.IngredientId == id))
            return Problem(statusCode: 409, title: usedByCampaign);
        // 盤點（PR 2-11）：進行中或已完成的盤點單、或已經輸入過數量的品項都是紀錄，不能刪；外鍵是第二道防線。
        // 已取消、從來沒數過的品項不算（例如建錯食材後開始全盤、發現後取消）：跟著食材一起刪除，否則全盤一次會把所有食材鎖死。
        // 已取消的盤點單不能再輸入數量，所以檢查之後這些品項不會變成「數過」
        // 退回過的已取消單也算紀錄：退回時要重盤的品項被清空，看不出曾經數過
        if (await db.InventoryCountLines.AnyAsync(l => l.IngredientId == id
                && (l.CountedQty != null || db.InventoryCounts.Any(c => c.Id == l.InventoryCountId
                    && (c.Status != InventoryCountStatus.Cancelled || c.ReturnedAt != null)))))
            return Problem(statusCode: 409, title: usedByCount);
        // 刪除時用同樣的條件：檢查之後剛好開始的盤點，它的品項不會被一起刪掉，而是由外鍵擋下刪除食材（409）
        db.InventoryCountLines.RemoveRange(await db.InventoryCountLines.Where(l => l.IngredientId == id && l.CountedQty == null
                && db.InventoryCounts.Any(c => c.Id == l.InventoryCountId && c.Status == InventoryCountStatus.Cancelled && c.ReturnedAt == null))
            .ToListAsync());
        // 出餐、進貨與損耗（PR 2-10）紀錄是報表（食材消耗、損耗）的來源，與「有出餐紀錄的商品不能刪除」相同的原則（PR 2-5）。
        // 只在程式檢查、沒有外鍵。檢查之後、刪除之前冒出新紀錄的情況：
        // - 出餐、進貨：要有配方或叫貨單，兩者都有外鍵擋住刪除
        // - 損耗：可以登記在沒有配方、沒有叫貨單的食材上，但損耗會用 UPDATE 扣庫存，食材的版本號跟著改變，
        //   下面的刪除被樂觀鎖擋下（409）；反過來刪除先完成時，損耗的 UPDATE 影響 0 筆，整批回滾並說明食材已被刪除
        if (await db.StockLogs.AnyAsync(l => l.IngredientId == id && l.Type != StockLogType.Adjust))
            return Problem(statusCode: 409, title: hasStockLogs);

        // 只剩期初庫存與手動調整紀錄（例如建錯的食材）：跟著食材一起刪除，不留下指向不存在食材的紀錄。
        // 檢查之後若剛好有人調整了庫存，食材的版本號會改變，下面的刪除會被樂觀鎖擋下（409）
        // 先鎖住食材再刪異動紀錄（PR 2-11，和所有改庫存的操作相同的順序）：盤點取快照時鎖住食材再讀紀錄，
        // 刪除若先刪紀錄、再刪食材，盤點會讀不到（或等待）這些紀錄，刪除又因盤點單的外鍵回滾，快照就少算了期初庫存
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlAsync($"SELECT Id FROM Ingredients WITH (UPDLOCK, ROWLOCK, INDEX(PK_Ingredients)) WHERE Id = {id}");
        db.StockLogs.RemoveRange(await db.StockLogs.Where(l => l.IngredientId == id).ToListAsync());

        db.Ingredients.Remove(ingredient);
        try
        {
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            // 刪除語句帶有 WHERE RowVersion = 讀取時的值，影響 0 筆有兩種可能（與 ProductService.TrySaveAsync 相同的判斷）：
            // 已被別人刪除 → 404；還在但被修改了（例如出餐扣庫存）→ 409，請使用者重新整理
            db.ChangeTracker.Clear();
            return await db.Ingredients.AnyAsync(i => i.Id == id)
                ? Problem(statusCode: 409, title: "資料已被其他人修改，請重新整理後再試")
                : NotFound();
        }
        catch (DbUpdateException ex) when (ex.IsViolationOf(AppDbContext.FkInventoryCountLineIngredient))
        {
            // 檢查之後、刪除之前，剛好有人開始了包含這項食材的盤點 → 409 而不是 500
            return Problem(statusCode: 409, title: usedByCount);
        }
        catch (DbUpdateException ex) when (ex.IsViolationOf(AppDbContext.FkRecipeItemIngredient))
        {
            // 第二道防線：檢查之後、刪除之前，剛好有人把這個食材加進配方，外鍵擋下刪除 → 409 而不是 500
            return Problem(statusCode: 409, title: usedByRecipe);
        }
        catch (DbUpdateException ex) when (ex.IsViolationOf(AppDbContext.FkPurchaseOrderLineIngredient))
        {
            // 同上：檢查之後、刪除之前，剛好有人把這個食材加進叫貨單
            return Problem(statusCode: 409, title: usedByPurchaseOrder);
        }
        catch (DbUpdateException ex) when (ex.IsViolationOf(AppDbContext.FkCampaignItemIngredient))
        {
            // 同上：檢查之後、刪除之前，剛好有人把這個食材加進庫存活動
            return Problem(statusCode: 409, title: usedByCampaign);
        }
        return NoContent();   // 204：刪除成功，不回傳內容
    }

    private const string UnitCostForbiddenMessage = "食材單價由總部設定，門市無法修改";
    private const string MinOrderRuleForbiddenMessage = "最低訂購量與是否強制由總部設定，門市無法修改";
    private const string DuplicateNameMessage = "食材名稱已存在";

    /// <summary>
    /// 「總部管理的食材」：總部設定過單價或強制最低訂購量（店長無法設定這兩項，所以只可能是總部設的）。
    /// 店長對這類食材不能改名、不能改最低訂購量、不能刪除，但可以照常更新庫存等日常欄位；
    /// 店長自己建立的食材（單價 0、不強制）則可以完整管理。刪除、改名、改最低量都用這同一個判斷
    /// </summary>
    private static bool IsHeadquartersManaged(Ingredient ingredient) =>
        ingredient.UnitCost != 0 || ingredient.EnforceMinOrderQty;

    /// <summary>
    /// 店長修改時違反總部規則的原因；沒有違反時回傳 null。老闆不受限制。
    /// </summary>
    /// <remarks>
    /// - 單價、是否強制：一律只有總部能設定。叫貨金額與核准上限都以單價計算，
    ///   店長能改就能先調低單價、讓大額叫貨落在自己可核准的範圍內（設計文件：下單的人不能改核准門檻）
    /// - 總部管理的食材，店長不能改最低訂購量（否則可以改成 0 讓「強制」失效），
    ///   也不能改名（否則可以「把舊的改名、再新增一個同名的」，新食材沒有總部設定）
    /// 店長「沒送」或「送回相同的值」都允許：前端常把查到的整筆資料改完再送回來。
    /// </remarks>
    private string? HeadquartersFieldViolation(IngredientRequest req, Ingredient? existing)
    {
        if (User.GetStoreScope() is null)
            return null;   // 老闆（總部）

        if (req.UnitCost is decimal cost && cost != (existing?.UnitCost ?? 0))
            return UnitCostForbiddenMessage;
        if (req.EnforceMinOrderQty is bool enforce && enforce != (existing?.EnforceMinOrderQty ?? false))
            return MinOrderRuleForbiddenMessage;

        if (existing is not null && IsHeadquartersManaged(existing))
        {
            if (req.MinOrderQty is decimal min && min != existing.MinOrderQty)
                return MinOrderRuleForbiddenMessage;
            if (req.Name.Trim() != existing.Name)
                return "此食材由總部管理（已設定單價或強制最低訂購量），門市不能改名";
        }
        return null;
    }

    /// <summary>期初庫存或手動調整的異動紀錄（PR 2-5）。異動紀錄沒有操作者欄位（已知限制）</summary>
    private StockLog AdjustmentLog(int ingredientId, decimal change, decimal unitCost, string reason) => new()
    {
        IngredientId = ingredientId,
        Change = change,
        Type = StockLogType.Adjust,
        UnitCost = unitCost,
        Reason = reason,
        CreatedAt = clock.GetUtcNow().UtcDateTime,
    };

    /// <summary>最大庫存量有設定（大於 0）時不可小於安全庫存；資料庫也有對應的 CHECK 約束</summary>
    /// <remarks>訊息附上兩個數值：舊版前端沒有最大庫存量欄位，修改時沒帶會保留原值，使用者要知道是哪個值擋住了</remarks>
    private static string? StockLevelViolation(Ingredient ingredient) =>
        ingredient.MaxStockQty > 0 && ingredient.MaxStockQty < ingredient.SafetyStock
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"最大庫存量（{ingredient.MaxStockQty:0.##}）不可小於安全庫存（{ingredient.SafetyStock:0.##}）；最大庫存量 0 代表不設定")
            : null;

    // 單價屬於財務資訊：老闆與店長看得到，員工看不到（規則與叫貨單共用，見 CurrentUserExtensions.CanSeeCosts）
    // 每項食材附上今天有效的標準量與建議叫貨量（整批計算，不會逐項查詢資料庫）
    private async Task<List<IngredientResponse>> ToResponsesAsync(List<Ingredient> ingredients)
    {
        var levels = await stockLevels.GetSnapshotsAsync(ingredients);
        // 盲盤：盤點的人（員工）看不到進行中盤點單上食材的庫存
        var open = User.CanReviewInventoryCounts()
            ? []
            : await InventoryCountService.OpenCountStatusesAsync(db, ingredients.Select(i => i.Id).ToList());
        return ingredients.Select(i => IngredientResponse.From(i, levels[i.Id], User.CanSeeCosts(),
            InventoryCountService.StockVisibilityFor(open.TryGetValue(i.Id, out var status) ? status : null))).ToList();
    }

    private async Task<IngredientResponse> ToResponseAsync(Ingredient ingredient) =>
        await ToResponseAsync(ingredient, await stockLevels.GetSnapshotAsync(ingredient));

    private async Task<IngredientResponse> ToResponseAsync(Ingredient ingredient, StockLevelSnapshot level)
    {
        var open = User.CanReviewInventoryCounts() ? [] : await InventoryCountService.OpenCountStatusesAsync(db, [ingredient.Id]);
        return IngredientResponse.From(ingredient, level, User.CanSeeCosts(),
            InventoryCountService.StockVisibilityFor(open.TryGetValue(ingredient.Id, out var status) ? status : null));
    }

    /// <summary>
    /// 目前使用者「看得到」的食材：老闆看全部，其他人只看自己門市。
    /// 所有查詢都從這裡出發，門市過濾集中在一處，新增查詢時不會漏掉。
    /// </summary>
    private IQueryable<Ingredient> VisibleIngredients()
    {
        var storeId = User.GetStoreScope();
        return storeId is null ? db.Ingredients : db.Ingredients.Where(i => i.StoreId == storeId);
    }
}
