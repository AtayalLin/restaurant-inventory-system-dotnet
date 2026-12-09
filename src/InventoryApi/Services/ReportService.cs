using InventoryApi.Data;
using InventoryApi.Dtos;
using InventoryApi.Models;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Services;

/// <summary>
/// 營運報表（設計文件 3.8）：每日營運快報、商品銷售排行、食材消耗、低庫存清單（PR 2-5）；
/// 門市比較、庫存價值、收貨稽核、拆單標記（PR 2-5b，連鎖總部用）。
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
            .ToDictionary(x => DateOnly.FromDateTime(x.Day), x => new DailyServeTotals(x.Servings, x.Sales, x.Cost));

        // 進貨金額：實收數量 × 叫貨單上的單價（拒收的不算），依收貨的台灣日期
        var (purchaseStart, _) = TaipeiCalendar.DayRangeUtc(from, to);
        var purchases = (await PurchaseLines(storeId, purchaseStart, end)
                .GroupBy(p => p.ReceivedAt.AddHours(TaipeiHours).Date)
                .Select(g => new { Day = g.Key, Amount = g.Sum(p => p.Amount) })
                .ToListAsync())
            .ToDictionary(x => DateOnly.FromDateTime(x.Day), x => x.Amount);

        // 組裝報表（補零、上週比較、四捨五入、合計）與 Dapper 版本共用同一份程式：兩個版本的差別只在「怎麼查資料」
        return DailySummaryBuilder.Build(from, to, serves, purchases);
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
    /// 食材消耗：每項食材的理論用量（出餐依配方扣的量）、進貨量、調整量、損耗（PR 2-10）、盤點差異（PR 2-11）與理論成本，
    /// 依理論成本由高到低。每一種庫存異動都歸到一欄，各欄相加＝庫存變化（ReportTests 驗證）。
    /// 例外：盤點差異依「盤點日」入帳（業界做法），盤點與確認跨期時（例如月底盤點、隔天確認），
    /// 差異算在盤點那一期，庫存卻在確認時才變動，兩期各自不平；確認之後重查盤點那一期，數字會補上這筆差異。
    /// 期初、期末盤點之間的「理論 vs 實際用量」報表在 PR 2-12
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
                // 損耗（PR 2-10）：負數轉成正的數量；金額用登記當時的單價
                Wasted = -g.Sum(x => x.Log.Type == StockLogType.Waste ? x.Log.Change : 0),
                WasteCost = -g.Sum(x => x.Log.Type == StockLogType.Waste ? x.Log.Change * x.Log.UnitCost : 0),
                // 盤點差異（PR 2-11）：保留正負（負數＝短少）；金額用輸入盤點數量當時的單價
                Counted = g.Sum(x => x.Log.Type == StockLogType.Count ? x.Log.Change : 0),
                CountedCost = g.Sum(x => x.Log.Type == StockLogType.Count ? x.Log.Change * x.Log.UnitCost : 0),
            })
            .ToListAsync();

        // 排序要能完全決定順序：不同門市可以有同名、同成本的食材，最後依門市與食材 Id，每次查詢的順序都一樣。
        // 名稱用 Ordinal（逐字元）比較：預設的比較方式會隨伺服器的語系設定改變中文的先後順序
        return rows
            .Select(r => new ConsumptionRow(r.Id, r.StoreId, r.Name, r.Unit, r.Usage, r.Received, r.Adjusted, RoundMoney(r.Cost),
                r.Wasted, RoundMoney(r.WasteCost), r.Counted, RoundMoney(r.CountedCost)))
            .OrderByDescending(r => r.TheoreticalCost).ThenBy(r => r.Name, StringComparer.Ordinal)
            .ThenBy(r => r.StoreId).ThenBy(r => r.IngredientId)
            .ToList();
    }

    // ==================== 損耗報表（PR 2-10） ====================

    /// <summary>
    /// 損耗報表：期間內的損耗金額，依原因與食材統計，並和營業額比較（損耗占營業額）。
    /// 金額用登記當時的單價，之後漲價不會改變過去的報表
    /// </summary>
    public async Task<WasteReportResponse> WasteAsync(int? storeId, DateOnly from, DateOnly to)
    {
        var (start, end) = TaipeiCalendar.DayRangeUtc(from, to);
        var waste = db.StockLogs
            .Where(l => l.Type == StockLogType.Waste && l.CreatedAt >= start && l.CreatedAt < end)
            .Join(db.Ingredients, l => l.IngredientId, i => i.Id, (l, i) => new { Log = l, Ingredient = i })
            .Where(x => storeId == null || x.Ingredient.StoreId == storeId);

        // 一次查出（原因 × 食材）的小計，再在記憶體裡彙總成兩個表格：兩次分開查詢的話，
        // 中間剛好有人登記損耗，「依原因」和「依食材」的合計就會對不起來
        var detail = await waste
            .GroupBy(x => new { x.Log.WasteReason, x.Ingredient.Id, x.Ingredient.StoreId, x.Ingredient.Name, x.Ingredient.Unit })
            .Select(g => new
            {
                Reason = g.Key.WasteReason, g.Key.Id, g.Key.StoreId, g.Key.Name, g.Key.Unit, Entries = g.Count(),
                Quantity = -g.Sum(x => x.Log.Change), Cost = -g.Sum(x => x.Log.Change * x.Log.UnitCost),
            })
            .ToListAsync();
        var byReason = detail.GroupBy(d => d.Reason)
            .Select(g => new { Reason = g.Key, Entries = g.Sum(d => d.Entries), Cost = g.Sum(d => d.Cost) }).ToList();
        var byIngredient = detail.GroupBy(d => new { d.Id, d.StoreId, d.Name, d.Unit })
            .Select(g => new { g.Key.Id, g.Key.StoreId, g.Key.Name, g.Key.Unit, Quantity = g.Sum(d => d.Quantity), Cost = g.Sum(d => d.Cost) })
            .ToList();
        var sales = await Serves(storeId, start, end).SumAsync(r => (decimal?)(r.Quantity * r.UnitPrice)) ?? 0m;

        // 合計與占比用精確值計算，最後才四捨五入（避免「各列加起來」和「合計」差一點）
        var total = byReason.Sum(r => r.Cost);
        return new WasteReportResponse(
            RoundMoney(total), RoundMoney(sales), Percent(total, sales),
            byReason
                .Select(r => new WasteByReasonRow(r.Reason!.Value.ToString(), WasteReasons.Text(r.Reason!.Value), r.Entries,
                    RoundMoney(r.Cost), Percent(r.Cost, total)))
                .OrderByDescending(r => r.Cost).ThenBy(r => r.Reason, StringComparer.Ordinal)
                .ToList(),
            byIngredient
                .Select(r => new WasteByIngredientRow(r.Id, r.StoreId, r.Name, r.Unit, r.Quantity, RoundMoney(r.Cost)))
                .OrderByDescending(r => r.Cost).ThenBy(r => r.Name, StringComparer.Ordinal)
                .ThenBy(r => r.StoreId).ThenBy(r => r.IngredientId)
                .ToList());
    }

    // ==================== 低庫存清單 ====================

    /// <summary>
    /// 低庫存清單：低於今天有效的安全庫存（活動期間是活動的值）的食材，附上建議叫貨量與未到貨數量。
    /// 計算規則與食材 API 相同（StockLevelSnapshot），兩邊的數字一定一致
    /// </summary>
    /// <param name="canReviewCounts">能否檢視盤點差異；不能的人（員工）在盲盤期間看不到盤點單上食材的數字（見 LowStockRow）</param>
    public async Task<List<LowStockRow>> LowStockAsync(int? storeId, bool canReviewCounts)
    {
        var ingredients = await db.Ingredients.AsNoTracking()
            .Where(i => storeId == null || i.StoreId == storeId)
            .ToListAsync();
        var levels = await stockLevels.GetSnapshotsAsync(ingredients);
        var open = canReviewCounts
            ? []
            : await InventoryCountService.OpenCountStatusesAsync(db, ingredients.Select(i => i.Id).ToList());
        StockVisibility Visibility(int id) => InventoryCountService.StockVisibilityFor(open.TryGetValue(id, out var status) ? status : null);

        return ingredients
            .Where(i => levels[i.Id].BelowSafetyStock && Visibility(i.Id) != StockVisibility.Hidden)
            .OrderBy(i => i.StoreId).ThenBy(i => i.Name, StringComparer.Ordinal).ThenBy(i => i.Id)   // 與食材消耗相同，順序固定
            .Select(i =>
            {
                var s = levels[i.Id];
                var hideNumbers = Visibility(i.Id) != StockVisibility.Visible;
                return new LowStockRow(i.Id, i.StoreId, i.Name, i.Unit, hideNumbers ? null : i.Stock, s.SafetyStock, s.MaxStockQty,
                    s.PendingQty, s.InTransitQty, hideNumbers ? null : s.SuggestedOrderQty, s.CampaignName, hideNumbers);
            })
            .ToList();
    }

    // ==================== 連鎖總部報表（PR 2-5b） ====================

    /// <summary>
    /// 門市比較：每家店一列，同一套指標並排比較（業界做法：Restaurant365 的 Location Comparison）。
    /// 成本率要搭配營業額規模一起看（營業額高的店，同樣的成本率代表的金額不同），所以營業額一起列出
    /// </summary>
    public async Task<List<StoreComparisonRow>> StoreComparisonAsync(int? storeId, DateOnly from, DateOnly to)
    {
        var (start, end) = TaipeiCalendar.DayRangeUtc(from, to);
        var stores = await db.Stores.AsNoTracking().Where(s => storeId == null || s.Id == storeId)
            .Select(s => new { s.Id, s.Name }).ToListAsync();

        // 每一項指標各自在資料庫依門市加總，只傳回每家店一列
        var serves = await Serves(storeId, start, end)
            .GroupBy(r => r.StoreId)
            .Select(g => new { StoreId = g.Key, Servings = g.Sum(r => r.Quantity), Sales = g.Sum(r => r.Quantity * r.UnitPrice), Cost = g.Sum(r => r.Quantity * r.UnitCost) })
            .ToDictionaryAsync(x => x.StoreId);
        var purchases = await PurchaseLines(storeId, start, end)
            .GroupBy(p => p.StoreId)
            .Select(g => new { StoreId = g.Key, Amount = g.Sum(p => p.Amount) })
            .ToDictionaryAsync(x => x.StoreId, x => x.Amount);
        var inventory = await db.Ingredients.Where(i => storeId == null || i.StoreId == storeId)
            .GroupBy(i => i.StoreId)
            .Select(g => new
            {
                StoreId = g.Key,
                Value = g.Sum(i => i.Stock * i.UnitCost),
                Unpriced = g.Count(i => i.UnitCost == 0 && i.Stock > 0),
            })
            .ToDictionaryAsync(x => x.StoreId);
        var rejections = await (from receipt in db.GoodsReceipts
                                where (storeId == null || receipt.StoreId == storeId) && receipt.ReceivedAt >= start && receipt.ReceivedAt < end
                                from line in receipt.Lines
                                where line.RejectedQty > 0
                                group line by receipt.StoreId into g
                                select new { StoreId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.StoreId, x => x.Count);

        return stores
            .Select(s =>
            {
                var serve = serves.GetValueOrDefault(s.Id);
                decimal sales = serve?.Sales ?? 0, cost = serve?.Cost ?? 0;
                return new StoreComparisonRow(s.Id, s.Name, serve?.Servings ?? 0, RoundMoney(sales), RoundMoney(cost), Percent(cost, sales),
                    RoundMoney(purchases.GetValueOrDefault(s.Id)), RoundMoney(inventory.GetValueOrDefault(s.Id)?.Value ?? 0),
                    inventory.GetValueOrDefault(s.Id)?.Unpriced ?? 0, rejections.GetValueOrDefault(s.Id));
            })
            .OrderByDescending(r => r.Sales).ThenBy(r => r.StoreId)
            .ToList();
    }

    /// <summary>
    /// 庫存價值：每項食材的庫存 × 目前的單價，依價值由高到低，附合計。
    /// 只能算「現在」的價值：過去某一天的庫存沒有保留（要從異動紀錄回推，列為後續）
    /// </summary>
    public async Task<InventoryValuationResponse> InventoryValuationAsync(int? storeId)
    {
        var rows = await db.Ingredients.AsNoTracking()
            .Where(i => storeId == null || i.StoreId == storeId)
            .Select(i => new { i.Id, i.StoreId, i.Name, i.Unit, i.Stock, i.UnitCost, Value = i.Stock * i.UnitCost })
            .ToListAsync();

        var items = rows
            .OrderByDescending(r => r.Value).ThenBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.Id)
            .Select(r => new InventoryValueItem(r.Id, r.StoreId, r.Name, r.Unit, r.Stock, r.UnitCost, RoundMoney(r.Value)))
            .ToList();
        // 合計用精確值加總；另外告訴老闆有幾項有庫存、但總部還沒設定單價（價值算成 0，合計沒有包含它們）
        return new InventoryValuationResponse(items, RoundMoney(rows.Sum(r => r.Value)),
            rows.Count(r => r.UnitCost == 0 && r.Stock > 0));
    }

    /// <summary>
    /// 收貨稽核：拒收明細（原因與拒收金額，向供應商要求折讓的依據）與「下單與收貨為同一人」的收貨單
    /// （設計文件第 2 節的內部控制原則：允許但標記，事後由這張報表檢視）
    /// </summary>
    public async Task<ReceiptAuditResponse> ReceiptAuditAsync(int? storeId, DateOnly from, DateOnly to)
    {
        var (start, end) = TaipeiCalendar.DayRangeUtc(from, to);
        var receipts = db.GoodsReceipts.AsNoTracking()
            .Where(r => (storeId == null || r.StoreId == storeId) && r.ReceivedAt >= start && r.ReceivedAt < end);

        var total = await receipts.CountAsync();
        var withRejection = await receipts.CountAsync(r => r.Lines.Any(l => l.RejectedQty > 0));

        // 多取一筆，判斷是否超過上限（超過時只回傳前 MaxRows 筆，並標記 Truncated）
        var rejections = await (from receipt in receipts
                                from line in receipt.Lines
                                where line.RejectedQty > 0
                                join orderLine in db.PurchaseOrderLines
                                    on new { receipt.PurchaseOrderId, line.IngredientId } equals new { orderLine.PurchaseOrderId, orderLine.IngredientId }
                                orderby receipt.ReceivedAt descending, receipt.Id descending, line.IngredientId
                                select new ReceiptRejectionRow(receipt.Id, receipt.PurchaseOrderId, receipt.StoreId, receipt.ReceivedAt,
                                    receipt.ReceivedBy!.Username, line.IngredientId, line.Ingredient!.Name, line.Ingredient.Unit,
                                    line.RejectedQty, line.RejectReason ?? "", line.RejectedQty * orderLine.UnitCost))
            .Take(ReceiptAuditResponse.MaxRows + 1)
            .ToListAsync();
        var byOrderer = await receipts.Where(r => r.ReceivedByOrderer)
            .OrderByDescending(r => r.ReceivedAt).ThenByDescending(r => r.Id)
            .Select(r => new OrdererReceiptRow(r.Id, r.PurchaseOrderId, r.StoreId, r.ReceivedAt, r.ReceivedBy!.Username))
            .Take(ReceiptAuditResponse.MaxRows + 1)
            .ToListAsync();

        // 兩份清單各自標記是否被截斷：前端才知道是哪一份沒列完
        return new ReceiptAuditResponse(total, withRejection,
            rejections.Take(ReceiptAuditResponse.MaxRows).Select(r => r with { RejectedAmount = RoundMoney(r.RejectedAmount) }).ToList(),
            rejections.Count > ReceiptAuditResponse.MaxRows,
            byOrderer.Take(ReceiptAuditResponse.MaxRows).ToList(),
            byOrderer.Count > ReceiptAuditResponse.MaxRows);
    }

    /// <summary>
    /// 拆單標記（設計文件 3.2 的「事後」那一道，參考 Coupa 監控拆單的做法）：
    /// 同一門市、同一食材，7 天內有兩張以上「店長自行核准」的單，合計金額超過單張上限 → 標記給老闆檢視，不阻擋。
    /// </summary>
    /// <remarks>
    /// - 只看「店長層級、由店長核准」的單：老闆核准的單已經經過老闆把關。核准者的角色用核准「當時」記下的值，
    ///   店長之後升職、老闆之後降職，都不會改變過去的判斷
    /// - 上限用每張單「送出時」固定在單上的單張上限（規則之後被修改不影響）；一組單的上限不同時取最高的，
    ///   用最寬鬆的標準判斷，被標記的就一定值得老闆看
    /// - **每一張單都是一個 7 天視窗的起點**（從它的送出時間起算，不含第 7 天整的同一時刻）：視窗裡有兩張以上、
    ///   合計超過上限就標記；完全包含在前一個已標記視窗裡的不重複列出。同一張單可能出現在相鄰的兩組（兩組都超過上限）
    /// - **分組結果不受查詢期間影響**：每個視窗只由它自己 7 天內的單決定，所以前後各多查 7 天，
    ///   列出和查詢期間有交集的視窗。照月查時，11/28 與 12/2 的拆單在 11 月與 12 月都看得到，而且是同一組
    ///   （第一版用「標記後跳過」的貪婪分組，查詢起點不同，分組就不同，Code Review 第 2 輪發現）
    /// - 只算這項食材的金額（不是整張單）；**短收結案的單只算實收**（最多算到叫貨量），與每週累計相同的口徑：
    ///   沒送來的部分不是實際採購
    /// - 「整張單拆成幾張」（每張含多種食材）由事前的**每週累計上限**擋下（它加總的是整張單）；
    ///   這裡是事後的第二道，專門找「同一項食材的大量叫貨被拆開」，兩者互補
    /// </remarks>
    public async Task<SplitOrderFlagsResponse> SplitOrderFlagsAsync(int? storeId, DateOnly from, DateOnly to)
    {
        var (start, end) = TaipeiCalendar.DayRangeUtc(from, to);
        var (searchStart, searchEnd) = (start.AddDays(-7), end.AddDays(7));
        var lines = await (from order in db.PurchaseOrders.AsNoTracking()
                           where (storeId == null || order.StoreId == storeId)
                                 && order.SubmittedAt >= searchStart && order.SubmittedAt < searchEnd
                                 && order.ApprovalLevel == ApprovalLevel.Manager
                                 && order.ApprovedByRole == Auth.Roles.Manager
                                 && order.ApprovalMaxOrderAmount != null
                                 && order.Status != PurchaseOrderStatus.Pending && order.Status != PurchaseOrderStatus.Cancelled
                           from line in order.Lines
                           select new
                           {
                               order.StoreId, line.IngredientId, line.Ingredient!.Name, line.Ingredient.Unit,
                               OrderId = order.Id, order.SubmittedAt, ApprovedBy = order.ApprovedBy!.Username,
                               // 數量與金額用同一個口徑：短收結案的單只算實收（最多算到叫貨量）
                               Quantity = order.Status == PurchaseOrderStatus.Closed && line.ReceivedQty < line.OrderedQty
                                   ? line.ReceivedQty : line.OrderedQty,
                               line.UnitCost,
                               Cap = order.ApprovalMaxOrderAmount!.Value,
                           })
            .ToListAsync();

        var flags = new List<SplitOrderFlag>();
        foreach (var group in lines.GroupBy(l => (l.StoreId, l.IngredientId)))
        {
            var sorted = group.OrderBy(l => l.SubmittedAt).ThenBy(l => l.OrderId).ToList();
            var lastFlaggedEnd = -1;   // 上一個已標記視窗的最後一張單（用來排除「完全包含在裡面」的視窗）
            for (var i = 0; i < sorted.Count; i++)
            {
                // 以第 i 張單為起點，找出 7 天內的所有單
                var last = i;
                while (last + 1 < sorted.Count && sorted[last + 1].SubmittedAt < sorted[i].SubmittedAt.AddDays(7))
                    last++;

                var window = sorted.GetRange(i, last - i + 1);
                var total = window.Sum(l => l.Quantity * l.UnitCost);
                var cap = window.Max(l => l.Cap);
                // last <= lastFlaggedEnd：這個視窗的單全都在上一個已標記的視窗裡，不重複列出
                if (window.Count < 2 || total <= cap || last <= lastFlaggedEnd)
                    continue;
                lastFlaggedEnd = last;

                // 和查詢期間有交集才列出（前後多查的 7 天只是為了把跨期間的視窗湊完整）
                if (window.Any(l => l.SubmittedAt >= start && l.SubmittedAt < end))
                {
                    var first = window[0];
                    flags.Add(new SplitOrderFlag(first.StoreId, first.IngredientId, first.Name, first.Unit,
                        first.SubmittedAt, window[^1].SubmittedAt, RoundMoney(total), cap,
                        window.Select(l => new SplitFlagOrder(l.OrderId, l.SubmittedAt, l.ApprovedBy, l.Quantity, RoundMoney(l.Quantity * l.UnitCost))).ToList()));
                }
            }
        }

        var ordered = flags.OrderBy(f => f.StoreId).ThenBy(f => f.FirstSubmittedAt).ThenBy(f => f.IngredientId).ToList();
        return new SplitOrderFlagsResponse(ordered.Take(SplitOrderFlagsResponse.MaxGroups).ToList(),
            ordered.Count > SplitOrderFlagsResponse.MaxGroups);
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
        select new PurchaseLine { StoreId = receipt.StoreId, ReceivedAt = receipt.ReceivedAt, Amount = line.AcceptedQty * orderLine.UnitCost };

    // 用屬性初始化（而不是建構子）：EF Core 才能在這個投影之後繼續轉成 SQL（分組、加總）
    private sealed class PurchaseLine
    {
        public int StoreId { get; init; }
        public DateTime ReceivedAt { get; init; }
        public decimal Amount { get; init; }
    }

    private static decimal RoundMoney(decimal amount) => PurchaseOrderResponse.RoundMoney(amount);

    /// <summary>part ÷ whole × 100，四捨五入到小數 1 位；whole 為 0 時無法計算，回傳 null（不會除以 0）</summary>
    private static decimal? Percent(decimal part, decimal whole) =>
        whole == 0 ? null : decimal.Round(part / whole * 100, 1, MidpointRounding.AwayFromZero);
}
