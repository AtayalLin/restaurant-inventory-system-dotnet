using InventoryApi.Data;
using InventoryApi.Dtos;
using InventoryApi.Models;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Services;

/// <summary>
/// 營運報表（PR 2-5，設計文件 3.8）：每日營運快報、商品銷售排行、食材消耗、低庫存清單。
/// </summary>
/// <remarks>
/// 共同規則：
/// - 期間以台灣日期計算（頭尾都包含）。查詢條件換成 UTC 範圍直接比較欄位，讓索引用得到；
///   分組時才把時間換成台灣日期
/// - 營業額與食材成本用出餐「當時」的售價與每份成本（ServeRecord 的快照），之後改價不影響過去的報表
/// - 金額先加總精確值，輸出時才四捨五入到小數 2 位；百分比四捨五入到小數 1 位
/// - storeId：null＝全部門市的合計（只有老闆）；門市範圍的決定見 <see cref="ResolveStoreAsync"/>
/// </remarks>
public class ReportService(AppDbContext db, StockLevelService stockLevels)
{
    /// <summary>
    /// 決定報表的門市：店長、員工一律是 Token 的門市（忽略請求的 storeId）；老闆可以指定門市，不指定＝全部門市。
    /// 老闆指定的門市不存在時回傳錯誤訊息
    /// </summary>
    public async Task<(int? StoreId, string? Error)> ResolveStoreAsync(int? storeScope, int? requestedStoreId)
    {
        if (storeScope is not null)
            return (storeScope, null);
        if (requestedStoreId is int id && !await db.Stores.AnyAsync(s => s.Id == id))
            return (null, "指定的門市不存在");
        return (requestedStoreId, null);
    }

    // ==================== 每日營運快報 ====================

    /// <summary>
    /// 每日營運快報：每天的出餐份數、營業額、食材成本與成本率、進貨金額，並和上週同一天比較（業界的 Flash report）
    /// </summary>
    public async Task<DailySummaryResponse> DailySummaryAsync(int? storeId, DateOnly from, DateOnly to)
    {
        // 多查前 7 天，才能和「上週同一天」比較
        var (start, end) = TaipeiCalendar.DayRangeUtc(from.AddDays(-7), to);

        // 在資料庫依台灣日期分組加總（UTC ＋ 8 小時後取日期），只傳回每天一列，不把每一筆出餐紀錄讀進記憶體
        var serves = (await Serves(storeId, start, end)
                .GroupBy(r => r.CreatedAt.AddHours(TaipeiHours).Date)
                .Select(g => new
                {
                    Day = g.Key,
                    Servings = g.Sum(r => r.Quantity),
                    Sales = g.Sum(r => r.Quantity * r.UnitPrice),
                    Cost = g.Sum(r => r.Quantity * r.UnitCost),
                })
                .ToListAsync())
            .ToDictionary(x => DateOnly.FromDateTime(x.Day), x => (x.Servings, x.Sales, x.Cost));

        // 進貨金額：實收數量 × 叫貨單上的單價（拒收的不算），依收貨的台灣日期
        var (purchaseStart, _) = TaipeiCalendar.DayRangeUtc(from, to);
        var purchases = (await PurchaseLines(storeId, purchaseStart, end)
                .GroupBy(p => p.ReceivedAt.AddHours(TaipeiHours).Date)
                .Select(g => new { Day = g.Key, Amount = g.Sum(p => p.Amount) })
                .ToListAsync())
            .ToDictionary(x => DateOnly.FromDateTime(x.Day), x => x.Amount);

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
        var total = new DailySummaryTotal(inPeriod.Sum(d => d.Servings), RoundMoney(totalSales), RoundMoney(totalCost),
            Percent(totalCost, totalSales), RoundMoney(purchases.Values.Sum()));
        return new DailySummaryResponse(days, total);
    }

    // ==================== 商品銷售排行 ====================

    /// <summary>商品銷售排行：每項商品的份數、營業額、食材成本、成本率、毛利與營業額占比，依營業額由高到低</summary>
    public async Task<List<ProductSalesRow>> ProductSalesAsync(int? storeId, DateOnly from, DateOnly to)
    {
        var (start, end) = TaipeiCalendar.DayRangeUtc(from, to);
        var rows = await Serves(storeId, start, end)
            .GroupBy(r => r.ProductId)
            .Select(g => new
            {
                ProductId = g.Key,
                Servings = g.Sum(r => r.Quantity),
                Sales = g.Sum(r => r.Quantity * r.UnitPrice),
                Cost = g.Sum(r => r.Quantity * r.UnitCost),
            })
            .Join(db.Products, x => x.ProductId, p => p.Id, (x, p) => new { x.ProductId, p.StoreId, p.Name, x.Servings, x.Sales, x.Cost })
            .ToListAsync();

        var totalSales = rows.Sum(r => r.Sales);
        return rows
            .OrderByDescending(r => r.Sales).ThenBy(r => r.ProductId)
            .Select(r => new ProductSalesRow(r.ProductId, r.StoreId, r.Name, r.Servings, RoundMoney(r.Sales), RoundMoney(r.Cost),
                Percent(r.Cost, r.Sales), RoundMoney(r.Sales - r.Cost), Percent(r.Sales, totalSales)))
            .ToList();
    }

    // ==================== 食材消耗 ====================

    /// <summary>
    /// 食材消耗：每項食材的理論用量（出餐依配方扣的量）、進貨量與理論成本，依理論成本由高到低。
    /// 業界的「理論 vs 實際用量」需要盤點才算得出實際用量，列為後續功能
    /// </summary>
    public async Task<List<ConsumptionRow>> ConsumptionAsync(int? storeId, DateOnly from, DateOnly to)
    {
        var (start, end) = TaipeiCalendar.DayRangeUtc(from, to);
        var rows = await db.StockLogs
            .Where(l => l.CreatedAt >= start && l.CreatedAt < end)
            .Join(db.Ingredients, l => l.IngredientId, i => i.Id, (l, i) => new { Log = l, Ingredient = i })
            .Where(x => storeId == null || x.Ingredient.StoreId == storeId)
            .GroupBy(x => new { x.Ingredient.Id, x.Ingredient.StoreId, x.Ingredient.Name, x.Ingredient.Unit })
            .Select(g => new
            {
                g.Key.Id, g.Key.StoreId, g.Key.Name, g.Key.Unit,
                // 出餐的異動是負數（扣庫存），轉成正的用量；成本用每一筆異動當時的單價（不是食材目前的單價）
                Usage = -g.Sum(x => x.Log.Type == StockLogType.Serve ? x.Log.Change : 0),
                Cost = -g.Sum(x => x.Log.Type == StockLogType.Serve ? x.Log.Change * x.Log.UnitCost : 0),
                Received = g.Sum(x => x.Log.Type == StockLogType.Receive ? x.Log.Change : 0),
                Adjusted = g.Sum(x => x.Log.Type == StockLogType.Adjust ? x.Log.Change : 0),
            })
            .ToListAsync();

        // 排序要能完全決定順序：不同門市可以有同名、同成本的食材，最後依門市與食材 Id，每次查詢的順序都一樣。
        // 名稱用 Ordinal（逐字元）比較：預設的比較方式會隨伺服器的語系設定改變中文的先後順序
        return rows
            .Select(r => new ConsumptionRow(r.Id, r.StoreId, r.Name, r.Unit, r.Usage, r.Received, r.Adjusted, RoundMoney(r.Cost)))
            .OrderByDescending(r => r.TheoreticalCost).ThenBy(r => r.Name, StringComparer.Ordinal)
            .ThenBy(r => r.StoreId).ThenBy(r => r.IngredientId)
            .ToList();
    }

    // ==================== 低庫存清單 ====================

    /// <summary>
    /// 低庫存清單：低於今天有效的安全庫存（活動期間是活動的值）的食材，附上建議叫貨量與未到貨數量。
    /// 計算規則與食材 API 相同（StockLevelSnapshot），兩邊的數字一定一致
    /// </summary>
    public async Task<List<LowStockRow>> LowStockAsync(int? storeId)
    {
        var ingredients = await db.Ingredients.AsNoTracking()
            .Where(i => storeId == null || i.StoreId == storeId)
            .ToListAsync();
        var levels = await stockLevels.GetSnapshotsAsync(ingredients);

        return ingredients
            .Where(i => levels[i.Id].BelowSafetyStock)
            .OrderBy(i => i.StoreId).ThenBy(i => i.Name, StringComparer.Ordinal).ThenBy(i => i.Id)   // 與食材消耗相同，順序固定
            .Select(i =>
            {
                var s = levels[i.Id];
                return new LowStockRow(i.Id, i.StoreId, i.Name, i.Unit, i.Stock, s.SafetyStock, s.MaxStockQty,
                    s.PendingQty, s.InTransitQty, s.SuggestedOrderQty, s.CampaignName);
            })
            .ToList();
    }

    // ---------- 內部方法 ----------

    // 台灣時間＝UTC＋8（與 TaipeiCalendar 相同）；寫成常數讓 EF Core 轉成 SQL 的 DATEADD(hour, 8, ...)
    private const int TaipeiHours = 8;

    private IQueryable<ServeRecord> Serves(int? storeId, DateTime start, DateTime end) =>
        db.ServeRecords.AsNoTracking()
            .Where(r => (storeId == null || r.StoreId == storeId) && r.CreatedAt >= start && r.CreatedAt < end);

    /// <summary>期間內每一筆實收的進貨：收貨單的實收數量 × 叫貨單同一項食材的單價</summary>
    private IQueryable<PurchaseLine> PurchaseLines(int? storeId, DateTime start, DateTime end) =>
        from receipt in db.GoodsReceipts
        where (storeId == null || receipt.StoreId == storeId) && receipt.ReceivedAt >= start && receipt.ReceivedAt < end
        from line in receipt.Lines
        join orderLine in db.PurchaseOrderLines
            on new { receipt.PurchaseOrderId, line.IngredientId } equals new { orderLine.PurchaseOrderId, orderLine.IngredientId }
        select new PurchaseLine { ReceivedAt = receipt.ReceivedAt, Amount = line.AcceptedQty * orderLine.UnitCost };

    // 用屬性初始化（而不是建構子）：EF Core 才能在這個投影之後繼續轉成 SQL（分組、加總）
    private sealed class PurchaseLine
    {
        public DateTime ReceivedAt { get; init; }
        public decimal Amount { get; init; }
    }

    private static decimal RoundMoney(decimal amount) => PurchaseOrderResponse.RoundMoney(amount);

    /// <summary>part ÷ whole × 100，四捨五入到小數 1 位；whole 為 0 時無法計算，回傳 null（不會除以 0）</summary>
    private static decimal? Percent(decimal part, decimal whole) =>
        whole == 0 ? null : decimal.Round(part / whole * 100, 1, MidpointRounding.AwayFromZero);
}
