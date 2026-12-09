using System.Globalization;
using InventoryApi.Data;
using InventoryApi.Dtos;
using InventoryApi.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace InventoryApi.Services;

/// <summary>
/// 庫存標準量（PR 2-3b，設計文件 3.6）：由門市（店長）維護的安全庫存與最大庫存量。
/// </summary>
/// <remarks>
/// 這裡負責：
/// - 計算每項食材「今天」的標準量、未到貨數量與建議叫貨量（計算公式在 <see cref="StockLevelSnapshot"/>）
/// - 庫存活動的新增、修改、刪除：同一項食材的活動期間不可重疊（在門市鎖內檢查）
/// - 修改紀錄：誰、什麼時候、從多少改成多少
/// - 叫貨後超過最大庫存量的提醒（只提醒、不阻擋）
/// 標準量不影響核准：核准只看金額（設計文件 3.2），店長調高最大庫存量，不會放寬自己的核准門檻。
/// storeScope 的意義與其他 Service 相同：null＝老闆（不限門市），數字＝只能存取該門市。
/// </remarks>
public class StockLevelService(AppDbContext db, TimeProvider clock)
{
    private const string ConcurrentEditMessage = "庫存活動剛被其他人修改，請重新整理後再試";

    // ==================== 標準量與建議叫貨量 ====================

    /// <summary>
    /// 計算多項食材今天的標準量與建議叫貨量（以食材 Id 對應）。固定兩次查詢，不會因為食材變多而逐項查詢
    /// </summary>
    public async Task<Dictionary<int, StockLevelSnapshot>> GetSnapshotsAsync(IReadOnlyCollection<Ingredient> ingredients)
    {
        var ids = ingredients.Select(i => i.Id).Distinct().ToList();
        var today = TaipeiCalendar.ToTaipeiDate(Now);

        // 今天有效的活動（同一項食材的活動期間不重疊，所以最多一個；仍固定排序，結果不會因查詢計畫而不同）
        var activeItems = (await db.StockLevelCampaignItems.AsNoTracking()
                .Include(i => i.Campaign)
                .Where(i => ids.Contains(i.IngredientId) && i.Campaign!.StartDate <= today && today <= i.Campaign.EndDate)
                .OrderBy(i => i.Campaign!.StartDate).ThenBy(i => i.CampaignId)
                .ToListAsync())
            .GroupBy(i => i.IngredientId)
            .ToDictionary(g => g.Key, g => g.First());

        // 未到貨數量：所有「未結」的單（待核准、已核准、部分到貨）還沒收到的數量；
        // 已到齊、短收結案（未到的不會再來）、已取消的單不算
        var open = await db.PurchaseOrders
            .Where(o => o.Status == PurchaseOrderStatus.Pending || o.Status == PurchaseOrderStatus.Approved ||
                        o.Status == PurchaseOrderStatus.PartiallyReceived)
            .SelectMany(o => o.Lines.Where(l => ids.Contains(l.IngredientId)),
                // 超收（實收大於叫貨量，容差內允許，PR 2-4）的品項算 0：不能變成負數，抵掉其他單的在途量
                (o, l) => new
                {
                    l.IngredientId,
                    IsPending = o.Status == PurchaseOrderStatus.Pending,
                    Remaining = l.OrderedQty > l.ReceivedQty ? l.OrderedQty - l.ReceivedQty : 0,
                })
            .GroupBy(x => new { x.IngredientId, x.IsPending })
            .Select(g => new { g.Key.IngredientId, g.Key.IsPending, Qty = g.Sum(x => x.Remaining) })
            .ToDictionaryAsync(x => (x.IngredientId, x.IsPending), x => x.Qty);   // 查表，不必每項食材掃描整份結果

        return ingredients.DistinctBy(i => i.Id).ToDictionary(i => i.Id, i => StockLevelSnapshot.Create(
            i,
            activeItems.GetValueOrDefault(i.Id),
            pendingQty: open.GetValueOrDefault((i.Id, true)),
            inTransitQty: open.GetValueOrDefault((i.Id, false))));
    }

    /// <summary>單一食材的標準量與建議叫貨量（新食材還沒有 Id 也可以：沒有活動、也沒有叫貨單）</summary>
    public async Task<StockLevelSnapshot> GetSnapshotAsync(Ingredient ingredient) =>
        (await GetSnapshotsAsync([ingredient]))[ingredient.Id];

    /// <summary>
    /// 叫貨後超過最大庫存量的提醒（只提醒、不阻擋）：預估庫存＝現有庫存＋所有未結的單還沒到的數量（已包含這張單）。
    /// 只對還能修改的單（待核准、已核准）提醒；呼叫前必須已載入品項的食材
    /// </summary>
    public async Task<List<string>> OverMaxStockWarningsAsync(PurchaseOrder order)
    {
        if (order.Status is not (PurchaseOrderStatus.Pending or PurchaseOrderStatus.Approved))
            return [];

        var ingredients = order.Lines.Select(l => l.Ingredient!).ToList();
        var snapshots = await GetSnapshotsAsync(ingredients);
        var warnings = new List<string>();
        foreach (var ingredient in ingredients.OrderBy(i => i.Id))
        {
            var s = snapshots[ingredient.Id];
            var unarrived = s.PendingQty + s.InTransitQty;
            var projected = ingredient.Stock + unarrived;
            if (s.MaxStockQty <= 0 || projected <= s.MaxStockQty)
                continue;

            var source = s.CampaignName is null ? "" : $"（庫存活動「{s.CampaignName}」）";
            warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"{ingredient.Name} 叫貨後預估庫存 {projected:0.##}{ingredient.Unit}（現有 {ingredient.Stock:0.##} ＋ 未到貨 {unarrived:0.##}），" +
                $"超過最大庫存量 {s.MaxStockQty:0.##}{ingredient.Unit}{source}"));
        }
        return warnings;
    }

    // ==================== 修改紀錄 ====================

    /// <summary>
    /// 食材的平常值有變動時，加入一筆修改紀錄（和食材的修改在同一次 SaveChanges 寫入：要嘛一起成功，要嘛都不寫）
    /// </summary>
    public void LogIngredientChange(Ingredient ingredient, decimal oldSafetyStock, decimal oldMaxStockQty, int userId)
    {
        if (oldSafetyStock == ingredient.SafetyStock && oldMaxStockQty == ingredient.MaxStockQty)
            return;   // 只改了庫存或名稱等其他欄位：不是標準量的修改

        db.StockLevelChangeLogs.Add(new StockLevelChangeLog
        {
            StoreId = ingredient.StoreId,
            IngredientId = ingredient.Id,
            IngredientName = ingredient.Name,
            Action = StockLevelChangeAction.IngredientUpdated,
            OldSafetyStock = oldSafetyStock, NewSafetyStock = ingredient.SafetyStock,
            OldMaxStockQty = oldMaxStockQty, NewMaxStockQty = ingredient.MaxStockQty,
            ChangedByUserId = userId,
            ChangedAt = Now,
        });
    }

    /// <summary>新增食材時的初始值也留紀錄（Old 為 null）：避免「刪掉再用同名重建」後，查不到是誰設定了新的標準量</summary>
    public void LogIngredientCreated(Ingredient ingredient, int userId) =>
        db.StockLevelChangeLogs.Add(new StockLevelChangeLog
        {
            StoreId = ingredient.StoreId,
            Ingredient = ingredient,   // 新食材還沒有 Id，以導覽屬性指向，EF Core 寫入食材後會自動填入
            IngredientName = ingredient.Name,
            Action = StockLevelChangeAction.IngredientCreated,
            NewSafetyStock = ingredient.SafetyStock,
            NewMaxStockQty = ingredient.MaxStockQty,
            ChangedByUserId = userId,
            ChangedAt = Now,
        });

    /// <summary>查詢修改紀錄（新的在前、最多 take 筆），可依食材篩選</summary>
    public Task<List<StockLevelChangeLog>> GetHistoryAsync(int? storeScope, int? ingredientId, int take) =>
        db.StockLevelChangeLogs.AsNoTracking()
            .Include(l => l.ChangedBy)
            .Where(l => storeScope == null || l.StoreId == storeScope)
            .Where(l => ingredientId == null || l.IngredientId == ingredientId)
            .OrderByDescending(l => l.ChangedAt).ThenByDescending(l => l.Id)
            .Take(take)
            .ToListAsync();

    // ==================== 庫存活動 ====================

    /// <summary>
    /// 列出可見的活動（老闆看全部，店長看自己門市），依開始日期排序、最多 take 筆。
    /// 活動會一直累積，預設只列出還沒結束的（進行中與未來的）；查歷史時才包含已結束的。
    /// 依日期（而不是門市）排序，門市多的時候，不會被某一家店的活動佔滿筆數；老闆也可以用 storeId 指定門市
    /// </summary>
    public Task<List<StockLevelCampaign>> GetCampaignsAsync(int? storeScope, int? storeId, bool includeEnded, int take)
    {
        var today = TaipeiCalendar.ToTaipeiDate(Now);
        return WithDetails(VisibleCampaigns(storeScope)).AsNoTracking()
            .Where(c => storeId == null || c.StoreId == storeId)
            .Where(c => includeEnded || c.EndDate >= today)
            .OrderBy(c => c.StartDate).ThenBy(c => c.Id)
            .Take(take)
            .ToListAsync();
    }

    /// <summary>查詢單一活動；不存在或屬於他店時回傳 null</summary>
    public Task<StockLevelCampaign?> GetCampaignAsync(int id, int? storeScope) =>
        WithDetails(VisibleCampaigns(storeScope)).AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);

    /// <param name="storeId">門市：店長傳入 Token 的門市；老闆傳入請求指定的門市（可能為 null）</param>
    public async Task<ServiceResult<StockLevelCampaign>> CreateCampaignAsync(StockLevelCampaignCreateRequest req, int? storeId, int userId)
    {
        if (storeId is null)
            return ServiceResult<StockLevelCampaign>.Fail(ResultStatus.Invalid, "老闆建立庫存活動時必須指定 storeId");
        if (!await db.Stores.AnyAsync(s => s.Id == storeId))
            return ServiceResult<StockLevelCampaign>.Fail(ResultStatus.Invalid, "指定的門市不存在");

        var ingredients = await LoadIngredientsAsync(req, storeId.Value);
        if (ingredients is null)
            return ServiceResult<StockLevelCampaign>.Fail(ResultStatus.Invalid, InvalidIngredientMessage);

        var campaign = new StockLevelCampaign
        {
            StoreId = storeId.Value,
            Name = req.Name.Trim(),
            StartDate = req.StartDate!.Value,
            EndDate = req.EndDate!.Value,
            CreatedByUserId = userId,
            CreatedAt = Now,
            Items = req.Items.Select(i => new StockLevelCampaignItem
            {
                IngredientId = i.IngredientId!.Value, SafetyStock = i.SafetyStock!.Value, MaxStockQty = i.MaxStockQty!.Value,
            }).ToList(),
        };
        foreach (var item in campaign.Items)
            AddCampaignLog(campaign, ingredients[item.IngredientId], StockLevelChangeAction.CampaignCreated, before: null, after: item, userId);

        db.StockLevelCampaigns.Add(campaign);
        if (await SaveWithoutOverlapAsync(campaign) is { } failure)
            return failure;
        return ServiceResult<StockLevelCampaign>.Ok((await GetCampaignAsync(campaign.Id, null))!);
    }

    /// <summary>修改活動：名稱、期間、食材清單整份取代（門市不變），每項有變動的食材都留紀錄</summary>
    public async Task<ServiceResult<StockLevelCampaign>> UpdateCampaignAsync(int id, StockLevelCampaignUpdateRequest req,
        int? storeScope, int userId)
    {
        var campaign = await VisibleCampaigns(storeScope).Include(c => c.Items).ThenInclude(i => i.Ingredient)
            .FirstOrDefaultAsync(c => c.Id == id);
        if (campaign is null)
            return ServiceResult<StockLevelCampaign>.Fail(ResultStatus.NotFound);
        if (!campaign.RowVersion.SequenceEqual(req.RowVersion!))
            return ServiceResult<StockLevelCampaign>.Fail(ResultStatus.Conflict, ConcurrentEditMessage);

        var ingredients = await LoadIngredientsAsync(req, campaign.StoreId);
        if (ingredients is null)
            return ServiceResult<StockLevelCampaign>.Fail(ResultStatus.Invalid, InvalidIngredientMessage);

        db.Entry(campaign).Property(c => c.RowVersion).OriginalValue = req.RowVersion!;
        var periodChanged = campaign.Name != req.Name.Trim() || campaign.StartDate != req.StartDate || campaign.EndDate != req.EndDate;

        // 從活動移除的食材：紀錄寫「移除前」的名稱與期間（它從來沒在新的期間套用過），所以要在改欄位之前記錄。
        // 留在活動裡的食材：紀錄寫新的名稱與期間；原本的期間在前一筆紀錄（新增或上次修改）裡，依時間排列就看得出變化
        foreach (var removed in campaign.Items.Where(i => req.Items.All(r => r.IngredientId != i.IngredientId)).ToList())
        {
            AddCampaignLog(campaign, removed.Ingredient!, StockLevelChangeAction.CampaignUpdated, removed, after: null, userId);
            campaign.Items.Remove(removed);
        }

        campaign.Name = req.Name.Trim();
        campaign.StartDate = req.StartDate!.Value;
        campaign.EndDate = req.EndDate!.Value;
        campaign.UpdatedByUserId = userId;
        campaign.UpdatedAt = Now;
        // 只改食材清單時，活動本身的欄位可能完全沒變（同一時間點修改），版本號就不會前進；
        // 明確標記為已修改，確保一定送出 UPDATE（PR 2-1、2-2 學到的教訓）
        db.Entry(campaign).Property(c => c.UpdatedAt).IsModified = true;

        // 食材清單：逐項比對，原地更新、移除、新增（不整份刪掉重建，唯一索引不會在同一次寫入中撞到）
        var before = campaign.Items.ToDictionary(i => i.IngredientId, i => (i.SafetyStock, i.MaxStockQty));
        foreach (var r in req.Items)
        {
            var item = campaign.Items.FirstOrDefault(i => i.IngredientId == r.IngredientId);
            if (item is null)
            {
                item = new StockLevelCampaignItem { IngredientId = r.IngredientId!.Value };
                campaign.Items.Add(item);
            }
            var old = before.TryGetValue(item.IngredientId, out var b) ? new StockLevelCampaignItem
                { SafetyStock = b.SafetyStock, MaxStockQty = b.MaxStockQty } : null;
            item.SafetyStock = r.SafetyStock!.Value;
            item.MaxStockQty = r.MaxStockQty!.Value;

            // 數值有變，或活動的名稱、期間有變（同樣的數值套用在不同期間，也是修改）
            if (old is null || periodChanged || old.SafetyStock != item.SafetyStock || old.MaxStockQty != item.MaxStockQty)
                AddCampaignLog(campaign, ingredients[item.IngredientId], StockLevelChangeAction.CampaignUpdated, old, item, userId);
        }

        if (await SaveWithoutOverlapAsync(campaign) is { } failure)
        {
            // 寫入衝突可能是「活動剛被別人刪除」：已不存在就回 404（與刪除相同），不叫使用者重新整理再試
            db.ChangeTracker.Clear();
            return failure.Status == ResultStatus.Conflict && !await db.StockLevelCampaigns.AnyAsync(c => c.Id == id)
                ? ServiceResult<StockLevelCampaign>.Fail(ResultStatus.NotFound)
                : failure;
        }
        db.ChangeTracker.Clear();
        return ServiceResult<StockLevelCampaign>.Ok((await GetCampaignAsync(campaign.Id, null))!);
    }

    /// <summary>
    /// 刪除活動（真的刪除）：刪除前把每項食材的設定寫進修改紀錄，稽核時查得到。
    /// 與修改相同，必須帶上檢視時的版本號：不能刪掉一個剛被別人改過、自己沒看過的活動
    /// </summary>
    public async Task<ServiceResult<StockLevelCampaign>> DeleteCampaignAsync(int id, byte[] rowVersion, int? storeScope, int userId)
    {
        var campaign = await VisibleCampaigns(storeScope).Include(c => c.Items).ThenInclude(i => i.Ingredient)
            .FirstOrDefaultAsync(c => c.Id == id);
        if (campaign is null)
            return ServiceResult<StockLevelCampaign>.Fail(ResultStatus.NotFound);
        if (!campaign.RowVersion.SequenceEqual(rowVersion))
            return ServiceResult<StockLevelCampaign>.Fail(ResultStatus.Conflict, ConcurrentEditMessage);

        db.Entry(campaign).Property(c => c.RowVersion).OriginalValue = rowVersion;
        foreach (var item in campaign.Items)
            AddCampaignLog(campaign, item.Ingredient!, StockLevelChangeAction.CampaignDeleted, item, after: null, userId);
        db.StockLevelCampaigns.Remove(campaign);

        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            // 刪除語句帶有 WHERE RowVersion = 讀取時的值，影響 0 筆有兩種可能（與刪除食材相同的判斷）：
            // 已被別人刪除 → 404；還在但被修改了 → 409，請使用者重新整理
            db.ChangeTracker.Clear();
            return await db.StockLevelCampaigns.AnyAsync(c => c.Id == id)
                ? ServiceResult<StockLevelCampaign>.Fail(ResultStatus.Conflict, ConcurrentEditMessage)
                : ServiceResult<StockLevelCampaign>.Fail(ResultStatus.NotFound);
        }
        return ServiceResult<StockLevelCampaign>.Ok(campaign);
    }

    // ---------- 內部方法 ----------

    private const string InvalidIngredientMessage = "活動中有食材不存在或不屬於此門市";

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private IQueryable<StockLevelCampaign> VisibleCampaigns(int? storeScope) =>
        storeScope is null ? db.StockLevelCampaigns : db.StockLevelCampaigns.Where(c => c.StoreId == storeScope);

    private static IQueryable<StockLevelCampaign> WithDetails(IQueryable<StockLevelCampaign> query) =>
        query.Include(c => c.Items).ThenInclude(i => i.Ingredient)
            .Include(c => c.CreatedBy).Include(c => c.UpdatedBy);

    /// <summary>取出活動用到的食材；任何一項不存在或屬於他店時回傳 null（不透露他店有沒有這項食材）</summary>
    private async Task<Dictionary<int, Ingredient>?> LoadIngredientsAsync(StockLevelCampaignContent req, int storeId)
    {
        var ids = req.Items.Select(i => i.IngredientId!.Value).ToList();
        var ingredients = await db.Ingredients.Where(i => ids.Contains(i.Id) && i.StoreId == storeId).ToDictionaryAsync(i => i.Id);
        return ingredients.Count == ids.Count ? ingredients : null;
    }

    /// <summary>
    /// 活動的修改紀錄。名稱與期間另外存一份：活動刪除後（外鍵設為 null）紀錄仍然看得懂。
    /// 以導覽屬性指向活動：新活動還沒有 Id，EF Core 會先寫入活動、再把 Id 填進紀錄，兩者在同一次 SaveChanges 中。
    /// 刪除的紀錄一開始就不指向活動：活動和紀錄在同一次寫入中一刪一增，指向即將刪除的活動沒有意義
    /// </summary>
    private void AddCampaignLog(StockLevelCampaign campaign, Ingredient ingredient, StockLevelChangeAction action,
        StockLevelCampaignItem? before, StockLevelCampaignItem? after, int userId)
    {
        var log = new StockLevelChangeLog
        {
            StoreId = campaign.StoreId,
            IngredientId = ingredient.Id,
            IngredientName = ingredient.Name,
            CampaignName = campaign.Name,
            CampaignStartDate = campaign.StartDate,
            CampaignEndDate = campaign.EndDate,
            Action = action,
            OldSafetyStock = before?.SafetyStock, NewSafetyStock = after?.SafetyStock,
            OldMaxStockQty = before?.MaxStockQty, NewMaxStockQty = after?.MaxStockQty,
            ChangedByUserId = userId,
            ChangedAt = Now,
            Campaign = action == StockLevelChangeAction.CampaignDeleted ? null : campaign,
        };
        db.StockLevelChangeLogs.Add(log);
    }

    /// <summary>
    /// 在門市鎖內檢查「同一項食材的活動期間不重疊」後寫入。
    /// 門市鎖包住「檢查 → 寫入」：否則同時送出的兩個重疊活動都檢查不到對方，兩個都會寫入
    /// </summary>
    private async Task<ServiceResult<StockLevelCampaign>?> SaveWithoutOverlapAsync(StockLevelCampaign campaign)
    {
        IDbContextTransaction transaction;
        try
        {
            transaction = await StoreLock.BeginAsync(db, StoreLock.StockLevelOperation, [campaign.StoreId]);
        }
        catch (StoreBusyException ex)
        {
            return ServiceResult<StockLevelCampaign>.Fail(ResultStatus.Busy, ex.Message);
        }
        await using var _ = transaction;

        if (await FindOverlapAsync(campaign) is { } overlap)
            return ServiceResult<StockLevelCampaign>.Fail(ResultStatus.Conflict, overlap);

        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            return ServiceResult<StockLevelCampaign>.Fail(ResultStatus.Conflict, ConcurrentEditMessage);
        }
        catch (DbUpdateException ex) when (ex.IsViolationOf(AppDbContext.FkCampaignItemIngredient) ||
                                           ex.IsViolationOf(AppDbContext.FkChangeLogIngredient))
        {
            // 食材檢查之後、寫入之前，剛好有人刪掉了其中一項食材。
            // 活動品項和修改紀錄都指向食材，先撞到哪一個外鍵取決於 EF Core 送出的順序，兩者都是同一個原因
            return ServiceResult<StockLevelCampaign>.Fail(ResultStatus.Invalid, InvalidIngredientMessage);
        }
        catch (DbUpdateException ex) when (ex.IsViolationOf(AppDbContext.UxCampaignItemIngredient) ||
                                           ex.IsViolationOf(AppDbContext.FkCampaignItemCampaign) ||
                                           ex.IsViolationOf(AppDbContext.FkChangeLogCampaign))
        {
            // 同一個活動被兩人同時修改（同一項食材加了兩次），或修改時活動剛好被刪除：
            // EF Core 可能先送出品項或紀錄的 INSERT，撞到唯一索引或外鍵，而不是活動本身的樂觀鎖，結果都是「剛被別人改過」
            return ServiceResult<StockLevelCampaign>.Fail(ResultStatus.Conflict, ConcurrentEditMessage);
        }
        await transaction.CommitAsync();
        return null;
    }

    /// <summary>活動中的食材，是否已在同一門市其他「期間重疊」的活動中；有的話回傳說明</summary>
    private async Task<string?> FindOverlapAsync(StockLevelCampaign campaign)
    {
        var ids = campaign.Items.Select(i => i.IngredientId).ToList();

        // 期間重疊的條件：A 開始 ≤ B 結束，且 B 開始 ≤ A 結束（端點相同也算重疊，因為兩天都包含在內）
        var overlap = await db.StockLevelCampaignItems
            .Where(i => ids.Contains(i.IngredientId) && i.CampaignId != campaign.Id &&
                        i.Campaign!.StoreId == campaign.StoreId &&
                        i.Campaign.StartDate <= campaign.EndDate && campaign.StartDate <= i.Campaign.EndDate)
            .OrderBy(i => i.IngredientId)
            .Select(i => new { Ingredient = i.Ingredient!.Name, i.Campaign!.Name, i.Campaign.StartDate, i.Campaign.EndDate })
            .FirstOrDefaultAsync();
        return overlap is null
            ? null
            : $"「{overlap.Ingredient}」已在庫存活動「{overlap.Name}」" +
              $"（{overlap.StartDate.ToString("yyyy'/'M'/'d", CultureInfo.InvariantCulture)}～" +
              $"{overlap.EndDate.ToString("yyyy'/'M'/'d", CultureInfo.InvariantCulture)}）中，同一項食材的活動期間不可重疊";
    }
}
