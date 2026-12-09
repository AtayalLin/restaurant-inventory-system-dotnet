using InventoryApi.Dtos;

namespace InventoryApi.Services;

/// <summary>某一天（台灣日期）的出餐加總：精確值，還沒有四捨五入</summary>
public readonly record struct DailyServeTotals(int Servings, decimal Sales, decimal Cost);

/// <summary>
/// 每日營運快報的組裝（PR 2-6 從 ReportService 抽出）：把「每天的加總」組成報表。
/// </summary>
/// <remarks>
/// EF Core 版本（<see cref="ReportService"/>）與 Dapper 版本（<see cref="DapperReportService"/>）都呼叫這裡：
/// 兩個版本只負責「從資料庫查出每天的加總」，補零、上週比較、四捨五入、合計的規則只有一份。
/// 這樣一致性測試比較的，就是兩種查詢寫法本身（PR 2-6）。
/// </remarks>
public static class DailySummaryBuilder
{
    /// <param name="serves">每天的出餐加總，需包含 from 的前 7 天（和上週同一天比較用）</param>
    /// <param name="purchases">每天的進貨金額（只需要期間內）</param>
    public static DailySummaryResponse Build(DateOnly from, DateOnly to,
        IReadOnlyDictionary<DateOnly, DailyServeTotals> serves, IReadOnlyDictionary<DateOnly, decimal> purchases)
    {
        var days = new List<DailySummaryDay>();
        for (var date = from; date <= to; date = date.AddDays(1))
        {
            var today = serves.GetValueOrDefault(date);
            var lastWeek = serves.GetValueOrDefault(date.AddDays(-7));
            days.Add(new DailySummaryDay(
                date, today.Servings, RoundMoney(today.Sales), RoundMoney(today.Cost), Percent(today.Cost, today.Sales),
                RoundMoney(purchases.GetValueOrDefault(date)),
                RoundMoney(lastWeek.Sales), Percent(today.Sales - lastWeek.Sales, lastWeek.Sales)));
        }

        // 合計用精確值重新加總，不是把每天四捨五入後的數字相加（避免累積誤差）
        var inPeriod = serves.Where(kv => kv.Key >= from && kv.Key <= to).Select(kv => kv.Value).ToList();
        var totalSales = inPeriod.Sum(d => d.Sales);
        var totalCost = inPeriod.Sum(d => d.Cost);
        var totalPurchases = purchases.Where(kv => kv.Key >= from && kv.Key <= to).Sum(kv => kv.Value);
        var total = new DailySummaryTotal(inPeriod.Sum(d => d.Servings), RoundMoney(totalSales), RoundMoney(totalCost),
            Percent(totalCost, totalSales), RoundMoney(totalPurchases));
        return new DailySummaryResponse(days, total);
    }

    private static decimal RoundMoney(decimal amount) => PurchaseOrderResponse.RoundMoney(amount);

    /// <summary>part ÷ whole × 100，四捨五入到小數 1 位；whole 為 0 時無法計算，回傳 null（不會除以 0）</summary>
    private static decimal? Percent(decimal part, decimal whole) =>
        whole == 0 ? null : decimal.Round(part / whole * 100, 1, MidpointRounding.AwayFromZero);
}
