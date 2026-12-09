using System.Globalization;
using InventoryApi.Data;
using InventoryApi.Dtos;
using InventoryApi.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace InventoryApi.Services;

/// <summary>
/// 損耗登記（PR 2-10，設計文件 3.9 節）：過期、掉落、做錯等「已知原因」的損失，扣庫存並留下紀錄。
/// </summary>
/// <remarks>
/// 為什麼要另外登記：差異報表（PR 2-12）把「實際用量 − 理論用量」拆成「已登記的損耗」與「無法解釋的差異」，
/// 沒有登記的損耗會全部變成無法解釋的差異，看不出錢漏在哪裡（Restaurant365 的 Actual vs Theoretical）。
/// </remarks>
public class WasteService(AppDbContext db, TimeProvider clock)
{
    /// <summary>損耗紀錄列表一次最多回傳的筆數（紀錄會一直累積，列表一定要有上限）</summary>
    private const int MaxListRows = 500;

    /// <summary>登記損耗：全部的品項都扣得到才寫入，任何一項不夠就整批不扣</summary>
    /// <remarks>
    /// 盤點期間照常可以登記（連鎖的大差異可能要等老闆好幾天，不能擋住現場作業）。損耗的時間是登記當下：
    /// 數完之後才登記的損耗，視為盤點之後才發生，確認時不會抵掉盤點差異。盤點之前就丟掉、事後才補登的，
    /// 會同時記成損耗與盤點短少——請在盤點前登記，或退回重盤（已知限制，見設計文件 3.9）
    /// </remarks>
    /// <param name="storeScope">店長、員工的門市（Token）；老闆為 null，要在請求中指定門市</param>
    /// <param name="byOwner">老闆登記：跟著系統設定「老闆可以建單」（老闆參與日常作業）；大型連鎖的總部不登記現場的損耗</param>
    /// <param name="canReviewCounts">能否檢視盤點差異；不能的人（員工）在盲盤期間，超過庫存的訊息不寫出盤點中食材的庫存</param>
    public async Task<ServiceResult<List<WasteEntryResponse>>> LogAsync(WasteRequest req, int? storeScope, int userId, bool byOwner,
        bool canSeeCosts, bool canReviewCounts)
    {
        // 先檢查「能不能登記」，再檢查內容：系統不允許老闆參與時，直接告訴老闆（與建單相同的順序）
        if (byOwner && !(await db.GetSystemSettingAsync()).OwnerCanCreatePurchaseOrders)
            return Fail(ResultStatus.Forbidden, "系統設定為「老闆不參與日常作業」，損耗請由門市人員登記");

        var storeId = storeScope ?? req.StoreId;
        if (storeId is null)
            return Fail(ResultStatus.Invalid, "老闆登記損耗時必須指定 storeId");
        if (!await db.Stores.AnyAsync(s => s.Id == storeId))
            return Fail(ResultStatus.Invalid, "指定的門市不存在");

        // 交易從這裡開始。有請求編號時，同時鎖住「這個人＋這個編號」（交易結束自動釋放）：
        // 同一個編號的兩個請求同時進來時排隊，第二個一定看得到第一個寫入的紀錄。
        // 只靠唯一索引不夠：兩個請求的品項完全不重疊時（食材、原因都不同），索引鍵不會衝突，兩批都會寫入
        IDbContextTransaction transaction;
        try
        {
            transaction = req.RequestId is { } lockId
                ? await StoreLock.BeginAsync(db, $"waste-request:{userId}:{lockId}", [storeId.Value])
                : await db.Database.BeginTransactionAsync();
        }
        catch (StoreBusyException ex)
        {
            return Fail(ResultStatus.Busy, ex.Message);
        }
        await using var _ = transaction;

        // 同一個請求編號已經登記過（重送）：回傳第一次的結果，不再扣庫存
        if (req.RequestId is { } requestId && await ExistingAsync(requestId, req.Lines!, storeId.Value, userId, canSeeCosts) is { } existing)
            return existing;

        var lines = req.Lines!;
        // 同一項食材可以因為不同原因各登記一項（例如過期 200g、掉落 50g）；同一個原因重複出現時請合併
        if (lines.GroupBy(l => (l.IngredientId, l.Reason)).Any(g => g.Count() > 1))
            return Fail(ResultStatus.Invalid, "同一項食材、同一個原因不能出現兩次，請合併成一項");
        var ids = lines.Select(l => l.IngredientId!.Value).Distinct().ToList();
        // 扣庫存依「每項食材的合計」檢查與更新：同一項食材的多個原因要加起來才是這次扣掉的量
        var totals = lines.GroupBy(l => l.IngredientId!.Value).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));

        var ingredients = await db.Ingredients.AsNoTracking()
            .Where(i => ids.Contains(i.Id) && i.StoreId == storeId)
            .ToDictionaryAsync(i => i.Id);
        if (ingredients.Count != ids.Count)
            return Fail(ResultStatus.Invalid, "有食材不存在或不屬於這家門市");

        // 先檢查一次，列出所有超過庫存的品項（現場一次就能看到要調整哪些）；
        // 真正的保證在下面的 UPDATE 條件：檢查之後若剛好有人出餐扣了庫存，UPDATE 影響 0 筆就整批回滾
        var shortages = totals.Where(t => t.Value > ingredients[t.Key].Stock).ToList();
        if (shortages.Count > 0)
        {
            // 盲盤（PR 2-11）：盤點中食材的庫存不寫進訊息，否則登記一筆很大的損耗就能問出確切的系統數量
            // （「超過庫存」本身仍透露範圍，見 ServeController.HideCountedStockAsync 的已知限制）
            var hidden = canReviewCounts
                ? []
                : (await InventoryCountService.OpenCountStatusesAsync(db, shortages.Select(t => t.Key).ToList())).Keys.ToHashSet();   // 盤點中、待確認都不給數字
            return Fail(ResultStatus.Unprocessable, "以下食材的損耗超過系統庫存（系統庫存可能不準，請先盤點或調整庫存）：" +
                string.Join("；", shortages.Select(t =>
                {
                    var i = ingredients[t.Key];
                    return hidden.Contains(i.Id)
                        ? string.Create(CultureInfo.InvariantCulture, $"{i.Name} 損耗 {t.Value:0.##}{i.Unit}（盤點中，不顯示庫存）")
                        : string.Create(CultureInfo.InvariantCulture, $"{i.Name} 損耗 {t.Value:0.##}{i.Unit}、庫存 {i.Stock:0.##}{i.Unit}");
                })));
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var logs = lines.Select(l =>
        {
            var ingredient = ingredients[l.IngredientId!.Value];
            var reason = Enum.Parse<WasteReason>(l.Reason!);
            return new StockLog
            {
                IngredientId = ingredient.Id,
                Change = -l.Quantity,
                Type = StockLogType.Waste,
                WasteReason = reason,
                Note = NormalizeNote(l.Note),
                Reason = $"損耗：{WasteReasons.Text(reason)}",
                UnitCost = ingredient.UnitCost,   // 當時的單價：之後漲價，過去的損耗金額不變
                CreatedByUserId = userId,
                RequestId = req.RequestId,
                CreatedAt = now,
            };
        }).ToList();

        // 庫存以單一 UPDATE 原子地扣掉（Stock = Stock − 損耗），與收貨相同的做法：
        // - 不「讀出 → 相減 → 寫回」：同時出餐或收貨時會蓋掉對方的異動
        // - 「扣完不能小於 0」寫在 UPDATE 的條件裡：影響 0 筆代表剛被別人扣掉，整批回滾（交易在離開時自動回滾）
        // - 依食材 Id 由小到大更新：兩批損耗依不同順序更新同樣的食材會死結
        // - 先改庫存、再寫異動紀錄（PR 2-11，所有改庫存的操作都一樣）：盤點取快照時鎖住食材，
        //   被擋住的操作一定還沒寫紀錄，之後寫的紀錄 Id 也一定比快照看到的大（InventoryCountTests 驗證順序）
        foreach (var (ingredientId, quantity) in totals.OrderBy(t => t.Key))
        {
            var updated = await db.Ingredients
                .Where(i => i.Id == ingredientId && i.Stock >= quantity)
                .ExecuteUpdateAsync(x => x.SetProperty(i => i.Stock, i => i.Stock - quantity));
            if (updated == 0)
            {
                // 影響 0 筆有兩種可能：食材剛被刪除，或庫存剛被別人扣掉。分開說明，使用者才知道要怎麼處理
                var name = ingredients[ingredientId].Name;
                return await db.Ingredients.AnyAsync(i => i.Id == ingredientId)
                    ? Fail(ResultStatus.Unprocessable, $"{name} 的庫存剛被其他人扣掉，損耗超過目前庫存，整批沒有登記，請重新整理後再試")
                    : Fail(ResultStatus.Invalid, $"{name} 剛被刪除，整批沒有登記，請重新整理後再試");
            }
        }
        db.StockLogs.AddRange(logs);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (req.RequestId is not null && ex.IsViolationOf(AppDbContext.UxStockLogRequest))
        {
            // 兩個相同編號的請求同時進來：都檢查不到對方，後寫入的被唯一索引擋下（第二道防線），回傳先寫入的那一次
            await transaction.RollbackAsync();
            db.ChangeTracker.Clear();
            return await ExistingAsync(req.RequestId.Value, lines, storeId.Value, userId, canSeeCosts)
                   ?? throw new InvalidOperationException("請求編號重複，但找不到先前的損耗紀錄");
        }

        await transaction.CommitAsync();

        var createdBy = await db.Users.Where(u => u.Id == userId).Select(u => u.Username).SingleOrDefaultAsync();
        return ServiceResult<List<WasteEntryResponse>>.Ok(logs
            .Select(log => ToResponse(log, storeId.Value, ingredients[log.IngredientId], createdBy, canSeeCosts))
            .ToList());
    }

    /// <summary>期間內的損耗紀錄（新的在前，最多 500 筆，超過時標示 Truncated）；storeId 為 null＝全部門市（只有老闆）</summary>
    public async Task<WasteListResponse> ListAsync(int? storeId, DateOnly from, DateOnly to, bool canSeeCosts)
    {
        var (start, end) = TaipeiCalendar.DayRangeUtc(from, to);
        var rows = await db.StockLogs.AsNoTracking()
            .Where(l => l.Type == StockLogType.Waste && l.CreatedAt >= start && l.CreatedAt < end)
            .Join(db.Ingredients, l => l.IngredientId, i => i.Id, (l, i) => new { Log = l, Ingredient = i })
            .Where(x => storeId == null || x.Ingredient.StoreId == storeId)
            .OrderByDescending(x => x.Log.CreatedAt).ThenByDescending(x => x.Log.Id)
            .Take(MaxListRows + 1)   // 多取一筆，判斷是否還有更多
            .Select(x => new
            {
                x.Log, x.Ingredient,
                CreatedBy = db.Users.Where(u => u.Id == x.Log.CreatedByUserId).Select(u => u.Username).FirstOrDefault(),
            })
            .ToListAsync();
        return new WasteListResponse(
            rows.Take(MaxListRows).Select(r => ToResponse(r.Log, r.Ingredient.StoreId, r.Ingredient, r.CreatedBy, canSeeCosts)).ToList(),
            Truncated: rows.Count > MaxListRows);
    }

    /// <summary>
    /// 同一個請求編號先前登記的紀錄（重送時回傳）：只認同一個人、同一家門市登記的，
    /// 別人剛好用了相同的編號時不會拿到對方的紀錄（回傳 null，照常登記）。
    /// 內容（食材、原因、數量）必須和先前那一次相同：不同時回 422，而不是把第一次的結果當成這次的成功，
    /// 否則這次送的品項會悄悄地沒有登記（業界冪等鍵的做法：同一個鍵只能代表同一個請求）
    /// </summary>
    private async Task<ServiceResult<List<WasteEntryResponse>>?> ExistingAsync(Guid requestId, List<WasteLineRequest> lines,
        int storeId, int userId, bool canSeeCosts)
    {
        var rows = await db.StockLogs.AsNoTracking()
            .Where(l => l.RequestId == requestId && l.Type == StockLogType.Waste && l.CreatedByUserId == userId)
            .Join(db.Ingredients.Where(i => i.StoreId == storeId), l => l.IngredientId, i => i.Id, (l, i) => new { Log = l, Ingredient = i })
            .OrderBy(x => x.Log.Id)
            .ToListAsync();
        if (rows.Count == 0)
            return null;
        // 備註也算內容：重送時改了備註，不能回傳舊備註卻讓使用者以為已經改好
        var previous = rows.Select(r => (r.Log.IngredientId, Reason: r.Log.WasteReason!.Value.ToString(), Quantity: -r.Log.Change, r.Log.Note))
            .OrderBy(x => x.IngredientId).ThenBy(x => x.Reason, StringComparer.Ordinal).ToList();
        var requested = lines.Select(l => (IngredientId: l.IngredientId!.Value, Reason: l.Reason!, l.Quantity, Note: NormalizeNote(l.Note)))
            .OrderBy(x => x.IngredientId).ThenBy(x => x.Reason, StringComparer.Ordinal).ToList();
        if (!previous.SequenceEqual(requested))
            return Fail(ResultStatus.Unprocessable, "這個請求編號已經用在內容不同的損耗登記；重新登記請產生新的編號");
        var createdBy = await db.Users.Where(u => u.Id == userId).Select(u => u.Username).SingleOrDefaultAsync();
        return ServiceResult<List<WasteEntryResponse>>.Ok(
            rows.Select(r => ToResponse(r.Log, storeId, r.Ingredient, createdBy, canSeeCosts)).ToList());
    }

    private static string? NormalizeNote(string? note) => string.IsNullOrWhiteSpace(note) ? null : note.Trim();

    private static WasteEntryResponse ToResponse(StockLog log, int storeId, Ingredient ingredient, string? createdBy, bool canSeeCosts)
    {
        var quantity = -log.Change;
        return new WasteEntryResponse(
            log.Id, storeId, ingredient.Id, ingredient.Name, ingredient.Unit,
            quantity, log.WasteReason!.Value.ToString(), WasteReasons.Text(log.WasteReason!.Value), log.Note,
            canSeeCosts ? log.UnitCost : null,
            canSeeCosts ? PurchaseOrderResponse.RoundMoney(quantity * log.UnitCost) : null,
            log.CreatedAt, createdBy);
    }

    private static ServiceResult<List<WasteEntryResponse>> Fail(ResultStatus status, string error) =>
        ServiceResult<List<WasteEntryResponse>>.Fail(status, error);
}
