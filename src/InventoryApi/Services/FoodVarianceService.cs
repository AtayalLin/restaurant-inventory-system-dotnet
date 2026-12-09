using System.Text.Json;
using InventoryApi.Data;
using InventoryApi.Dtos;
using InventoryApi.Models;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Services;

/// <summary>
/// 實際 vs 理論食材差異與期間結算（PR 2-12，設計文件 3.9 節）。
/// </summary>
/// <remarks>
/// <para>
/// 業界公式（Restaurant365、MarketMan、Toast xtraCHEF）：實際用量＝期初＋進貨－期末；理論用量＝出餐依配方；差異＝實際－理論。
/// 這個系統每一筆庫存變動都有異動紀錄，所以用紀錄拆出差異的來源：
/// 實際用量 ＝ 理論（出餐）＋ 已登記損耗 ＋ 無法解釋的差異（盤點短少）。手動調整（例如期初庫存、修正輸入錯誤）不算用量，另列。
/// </para>
/// <para>
/// 期初、期末數量由「目前庫存 − 這個時間之後的異動」回推。金額用每一筆異動當時的單價（成本快照），之後漲價不會改變過去的報表。
/// 盤點差異依盤點日入帳（PR 2-11）：盤點與確認跨期時，確認前查詢盤點那一期，期末數量會差這筆差異（已知限制）。
/// </para>
/// </remarks>
public class FoodVarianceService(AppDbContext db, TimeProvider clock)
{
    private static readonly JsonSerializerOptions SnapshotJson = new(JsonSerializerDefaults.Web);

    /// <summary>差異報表；這個期間已結算時回傳結算當下的快照</summary>
    public async Task<FoodVarianceResponse> ReportAsync(int storeId, DateOnly from, DateOnly to)
    {
        var closing = await db.PeriodClosings.AsNoTracking().Include(c => c.ClosedBy)
            .SingleOrDefaultAsync(c => c.StoreId == storeId && c.PeriodStart == from && c.PeriodEnd == to);
        if (closing is not null)
            return JsonSerializer.Deserialize<FoodVarianceResponse>(closing.SnapshotJson, SnapshotJson)! with
            {
                Closed = new PeriodClosingInfo(closing.Id, closing.PeriodStart, closing.PeriodEnd,
                    new UserStamp(closing.ClosedByUserId, closing.ClosedBy!.Username, closing.ClosedAt)),
            };
        return await ComputeAsync(storeId, from, to);
    }

    /// <summary>即時計算（不看結算）</summary>
    private async Task<FoodVarianceResponse> ComputeAsync(int storeId, DateOnly from, DateOnly to)
    {
        var (start, end) = TaipeiCalendar.DayRangeUtc(from, to);
        var ingredients = await db.Ingredients.AsNoTracking().Where(i => i.StoreId == storeId)
            .Select(i => new { i.Id, i.Name, i.Unit, i.Stock }).ToListAsync();

        // 期間開始之後的異動（含期間之後的，用來回推期初與期末），每項食材一列
        var flows = await db.StockLogs.AsNoTracking()
            .Where(l => l.CreatedAt >= start)
            .Join(db.Ingredients.Where(i => i.StoreId == storeId), l => l.IngredientId, i => i.Id, (l, i) => l)
            .GroupBy(l => l.IngredientId)
            .Select(g => new
            {
                IngredientId = g.Key,
                AfterStart = g.Sum(l => l.Change),
                AfterEnd = g.Sum(l => l.CreatedAt >= end ? l.Change : 0),
                Purchased = g.Sum(l => l.CreatedAt < end && l.Type == StockLogType.Receive ? l.Change : 0),
                Adjusted = g.Sum(l => l.CreatedAt < end && l.Type == StockLogType.Adjust ? l.Change : 0),
                Served = -g.Sum(l => l.CreatedAt < end && l.Type == StockLogType.Serve ? l.Change : 0),
                ServedCost = -g.Sum(l => l.CreatedAt < end && l.Type == StockLogType.Serve ? l.Change * l.UnitCost : 0),
                Wasted = -g.Sum(l => l.CreatedAt < end && l.Type == StockLogType.Waste ? l.Change : 0),
                WastedCost = -g.Sum(l => l.CreatedAt < end && l.Type == StockLogType.Waste ? l.Change * l.UnitCost : 0),
                Unexplained = -g.Sum(l => l.CreatedAt < end && l.Type == StockLogType.Count ? l.Change : 0),
                UnexplainedCost = -g.Sum(l => l.CreatedAt < end && l.Type == StockLogType.Count ? l.Change * l.UnitCost : 0),
            })
            .ToDictionaryAsync(f => f.IngredientId);

        var rows = ingredients
            .Select(i =>
            {
                flows.TryGetValue(i.Id, out var f);
                var opening = i.Stock - (f?.AfterStart ?? 0);
                var closingQty = i.Stock - (f?.AfterEnd ?? 0);
                decimal served = f?.Served ?? 0, wasted = f?.Wasted ?? 0, unexplained = f?.Unexplained ?? 0;
                decimal servedCost = f?.ServedCost ?? 0, wastedCost = f?.WastedCost ?? 0, unexplainedCost = f?.UnexplainedCost ?? 0;
                return new FoodVarianceRow(i.Id, i.Name, i.Unit, opening, f?.Purchased ?? 0, f?.Adjusted ?? 0, closingQty,
                    served, wasted, unexplained, served + wasted + unexplained,
                    RoundMoney(servedCost), RoundMoney(wastedCost), RoundMoney(unexplainedCost), RoundMoney(servedCost + wastedCost + unexplainedCost));
            })
            .Where(r => r.OpeningQty != 0 || r.ClosingQty != 0 || r.PurchasedQty != 0 || r.ActualQty != 0 || r.AdjustedQty != 0)
            .OrderByDescending(r => r.ActualCost).ThenBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.IngredientId)
            .ToList();

        var sales = await db.ServeRecords.AsNoTracking()
            .Where(r => r.StoreId == storeId && r.CreatedAt >= start && r.CreatedAt < end)
            .SumAsync(r => (decimal?)(r.Quantity * r.UnitPrice)) ?? 0;
        // 合計用精確值相加，最後才四捨五入（列的金額已經四捨五入，相加會有誤差）
        decimal theoretical = flows.Values.Sum(f => f.ServedCost), waste = flows.Values.Sum(f => f.WastedCost),
            unexplainedTotal = flows.Values.Sum(f => f.UnexplainedCost);
        var actual = theoretical + waste + unexplainedTotal;
        var settings = await db.GetSystemSettingAsync();
        var variance = Percent(actual - theoretical, sales);
        return new FoodVarianceResponse(storeId, from, to, RoundMoney(sales),
            RoundMoney(theoretical), RoundMoney(waste), RoundMoney(unexplainedTotal), RoundMoney(actual),
            Percent(theoretical, sales), Percent(actual, sales), variance,
            settings.TargetFoodCostPercent, settings.FoodVarianceAlertPercent,
            // 用沒有四捨五入的比例比較（與盤點門檻相同的原則，PR 2-11）
            settings.FoodVarianceAlertPercent > 0 && sales > 0 && (actual - theoretical) * 100 > settings.FoodVarianceAlertPercent * sales,
            await HasClosingFullCountAsync(storeId, from, to), null, rows);
    }

    /// <summary>期末全盤：期間最後 7 天內開始、已完成的全盤（每月或每期在期末全盤一次，業界做法）</summary>
    private async Task<bool> HasClosingFullCountAsync(int storeId, DateOnly from, DateOnly to)
    {
        var windowStart = to.AddDays(-6) < from ? from : to.AddDays(-6);
        var (start, end) = TaipeiCalendar.DayRangeUtc(windowStart, to);
        return await db.InventoryCounts.AnyAsync(c => c.StoreId == storeId && c.Scope == InventoryCountScope.Full
            && c.Status == InventoryCountStatus.Completed && c.StartedAt >= start && c.StartedAt < end);
    }

    // ==================== 期間結算 ====================

    /// <summary>
    /// 結算一個報表期間：期間要已經結束、和系統設定的報表期間完全一致、門市沒有進行中的盤點；
    /// 系統設定要求時，期末要有全盤。結算後存下差異報表的快照
    /// </summary>
    public async Task<ServiceResult<FoodVarianceResponse>> CloseAsync(int storeId, DateOnly periodStart, int userId)
    {
        var settings = await db.GetSystemSettingAsync();
        var period = ReportingCalendar.Containing(settings, periodStart);
        if (period.Start != periodStart)
            return Fail(ResultStatus.Invalid, $"periodStart 必須是報表期間的第一天（{period.Name} 從 {period.Start:yyyy-MM-dd} 開始）");
        var today = TaipeiCalendar.ToTaipeiDate(clock.GetUtcNow().UtcDateTime);
        if (period.End >= today)
            return Fail(ResultStatus.Unprocessable, $"{period.Name} 還沒結束（到 {period.End:yyyy-MM-dd}），結束之後才能結算");
        if (await db.PeriodClosings.AnyAsync(c => c.StoreId == storeId && c.PeriodStart == period.Start))
            return Fail(ResultStatus.Conflict, $"{period.Name} 已經結算過了");
        // 進行中的盤點確認後，差異依盤點日入帳，可能落在要結算的期間：先完成或取消。
        // 結算之後開始的盤點，實際盤點時間不能早於開始盤點（PR 2-11），所以不會再補登到已結算的期間
        if (await db.InventoryCounts.AnyAsync(c => c.StoreId == storeId
                && (c.Status == InventoryCountStatus.InProgress || c.Status == InventoryCountStatus.Submitted)))
            return Fail(ResultStatus.Unprocessable, "門市有進行中的盤點，請先確認或取消，再結算");
        var report = await ComputeAsync(storeId, period.Start, period.End);
        if (settings.RequireFullCountToClose && !report.HasClosingFullCount)
            return Fail(ResultStatus.Unprocessable, $"系統設定要求期末全盤：{period.Name} 的最後 7 天內沒有完成的全盤，不能結算");

        var closing = new PeriodClosing
        {
            StoreId = storeId, PeriodStart = period.Start, PeriodEnd = period.End,
            ClosedByUserId = userId, ClosedAt = clock.GetUtcNow().UtcDateTime,
            SnapshotJson = JsonSerializer.Serialize(report, SnapshotJson),
        };
        db.PeriodClosings.Add(closing);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex.IsViolationOf(AppDbContext.UxPeriodClosing))
        {
            return Fail(ResultStatus.Conflict, $"{period.Name} 已經結算過了");   // 同時結算兩次：唯一索引擋下
        }
        return ServiceResult<FoodVarianceResponse>.Ok(await ReportAsync(storeId, period.Start, period.End));
    }

    public async Task<List<PeriodClosingInfo>> ListClosingsAsync(int? storeId) =>
        await db.PeriodClosings.AsNoTracking().Where(c => storeId == null || c.StoreId == storeId)
            .OrderByDescending(c => c.PeriodStart).Take(100)
            .Select(c => new PeriodClosingInfo(c.Id, c.PeriodStart, c.PeriodEnd, new UserStamp(c.ClosedByUserId, c.ClosedBy!.Username, c.ClosedAt)))
            .ToListAsync();

    private static ServiceResult<FoodVarianceResponse> Fail(ResultStatus status, string error) =>
        ServiceResult<FoodVarianceResponse>.Fail(status, error);

    private static decimal RoundMoney(decimal amount) => PurchaseOrderResponse.RoundMoney(amount);

    private static decimal? Percent(decimal part, decimal whole) =>
        whole == 0 ? null : decimal.Round(part / whole * 100, 1, MidpointRounding.AwayFromZero);
}
