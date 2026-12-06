using System.ComponentModel.DataAnnotations;

namespace InventoryApi.Dtos;

/// <summary>
/// 報表的查詢條件（PR 2-5）：期間以台灣日期計算，頭尾都包含。
/// storeId 只有老闆能用（指定門市）；店長、員工一律以 Token 的門市為準
/// </summary>
public class ReportPeriodQuery : IValidatableObject
{
    public const int MaxDays = 366;

    // 可查詢的日期範圍：太極端的日期（例如 0001 年、9999 年）在換算 UTC 與「往前推 7 天比較上週」時會超出 .NET 的日期範圍
    public static readonly DateOnly EarliestDate = new(2000, 1, 1);
    public static readonly DateOnly LatestDate = new(2100, 12, 31);

    // 必填：設為可為 null 再加 [Required]，沒帶時回 400，而不是被當成 0001-01-01
    [Required(ErrorMessage = "請指定開始日期 from（台灣日期，例如 2026-12-01）")]
    public DateOnly? From { get; set; }

    [Required(ErrorMessage = "請指定結束日期 to（台灣日期，含當天）")]
    public DateOnly? To { get; set; }

    public int? StoreId { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var range = $"報表日期必須介於 {EarliestDate:yyyy-MM-dd}～{LatestDate:yyyy-MM-dd}";
        if (From < EarliestDate || To > LatestDate)
        {
            // 各自標在出錯的欄位上，前端才會把錯誤顯示在正確的輸入框
            if (From < EarliestDate)
                yield return new ValidationResult(range, [nameof(From)]);
            if (To > LatestDate)
                yield return new ValidationResult(range, [nameof(To)]);
        }
        else if (To < From)
            yield return new ValidationResult("結束日期不可早於開始日期", [nameof(To)]);
        // 期間上限：報表一次查太長的期間會很慢，一年內足夠涵蓋年度比較
        else if (To!.Value.DayNumber - From!.Value.DayNumber + 1 > MaxDays)
            yield return new ValidationResult($"報表期間最多 {MaxDays} 天", [nameof(To)]);
    }
}

/// <summary>每日營運快報的一天</summary>
/// <param name="FoodCostPercent">食材成本率 %＝食材成本 ÷ 營業額；沒有營業額時為 null（無法計算）</param>
/// <param name="PurchaseAmount">進貨金額：當天實收入庫的數量 × 叫貨單價（拒收的不算）</param>
/// <param name="LastWeekSales">上週同一天的營業額（同一個星期幾，比較才有意義）</param>
/// <param name="SalesChangePercent">比上週同一天成長多少 %；上週同一天沒有營業額時為 null</param>
public record DailySummaryDay(
    DateOnly Date, int Servings, decimal Sales, decimal FoodCost, decimal? FoodCostPercent,
    decimal PurchaseAmount, decimal LastWeekSales, decimal? SalesChangePercent);

public record DailySummaryTotal(int Servings, decimal Sales, decimal FoodCost, decimal? FoodCostPercent, decimal PurchaseAmount);

/// <summary>每日營運快報（GET /api/reports/daily-summary）：期間內每一天都列出，沒有營業的日子數字為 0</summary>
public record DailySummaryResponse(List<DailySummaryDay> Days, DailySummaryTotal Total);

/// <summary>商品銷售排行的一列（GET /api/reports/product-sales），依營業額由高到低</summary>
/// <param name="GrossProfit">毛利＝營業額 − 食材成本（不含人事等其他成本）</param>
/// <param name="SalesSharePercent">占期間總營業額的 %</param>
public record ProductSalesRow(
    int ProductId, int StoreId, string Name, int Servings, decimal Sales, decimal FoodCost,
    decimal? FoodCostPercent, decimal GrossProfit, decimal? SalesSharePercent);

/// <summary>食材消耗的一列（GET /api/reports/consumption），依理論成本由高到低</summary>
/// <param name="TheoreticalUsage">理論用量：出餐依配方扣除的數量（照配方「應該」用掉多少）</param>
/// <param name="ReceivedQty">期間內收貨入庫的數量</param>
/// <param name="AdjustedQty">期間內手動調整庫存的合計（負數＝調少，例如修正輸入錯誤）</param>
/// <param name="CountVarianceQty">期間內確認盤點的差異合計（PR 2-11；負數＝盤點短少，也就是無法解釋的差異）</param>
/// <param name="TheoreticalCost">理論成本＝Σ（每次出餐的用量 × 當時的食材單價）；與商品銷售排行的食材成本使用相同的基準</param>
public record ConsumptionRow(
    int IngredientId, int StoreId, string Name, string Unit,
    decimal TheoreticalUsage, decimal ReceivedQty, decimal AdjustedQty, decimal TheoreticalCost,
    decimal WastedQty, decimal WasteCost,    // 損耗（PR 2-10）
    decimal CountVarianceQty, decimal CountVarianceCost);   // 進貨 − 用量 − 損耗 ＋ 調整 ＋ 盤點差異 ＝ 庫存變化

/// <summary>
/// 低庫存清單的一列（GET /api/reports/low-stock）：今天有效的安全庫存（活動期間是活動的值）以下的食材。
/// 只有數量、沒有金額，員工也看得到（現場人員需要知道該補什麼）
/// </summary>
/// <remarks>
/// 盲盤（PR 2-11，見 InventoryCountService.StockVisibilityFor）：員工的清單在盤點中不列出盤點單上的食材
/// （列出就透露「庫存低於安全庫存」）；待確認時列出但不含數字（stock、suggestedOrderQty 為 null，stockHiddenForCount 為 true）
/// </remarks>
public record LowStockRow(
    int IngredientId, int StoreId, string Name, string Unit,
    decimal? Stock, decimal SafetyStock, decimal MaxStockQty,
    decimal PendingQty, decimal InTransitQty, decimal? SuggestedOrderQty, string? CampaignName, bool StockHiddenForCount);

// ==================== 連鎖總部報表（PR 2-5b） ====================

/// <summary>門市比較的一列（GET /api/reports/store-comparison），依營業額由高到低</summary>
/// <param name="InventoryValue">目前的庫存價值（庫存 × 食材目前的單價）；過去的庫存沒有保留，所以不受期間影響</param>
/// <param name="UnpricedIngredients">有庫存、但總部還沒設定單價的食材數（庫存價值沒有包含它們）</param>
/// <param name="RejectedReceiptLines">期間內有拒收的收貨品項數（供應商品質的參考）</param>
public record StoreComparisonRow(
    int StoreId, string StoreName, int Servings, decimal Sales, decimal FoodCost, decimal? FoodCostPercent,
    decimal PurchaseAmount, decimal InventoryValue, int UnpricedIngredients, int RejectedReceiptLines);

public record InventoryValueItem(int IngredientId, int StoreId, string Name, string Unit, decimal Stock, decimal UnitCost, decimal Value);

/// <summary>庫存價值（GET /api/reports/inventory-valuation）：每項食材的庫存 × 目前單價，依價值由高到低</summary>
/// <param name="TotalValue">用精確值加總後才四捨五入（和各項四捨五入後再相加，最多差幾分錢）</param>
/// <param name="UnpricedItemCount">有庫存、但總部還沒設定單價的品項數：價值算成 0，合計沒有包含它們</param>
public record InventoryValuationResponse(List<InventoryValueItem> Items, decimal TotalValue, int UnpricedItemCount);

/// <summary>收貨稽核的一筆拒收（拒收金額＝拒收數量 × 叫貨單價，向供應商要求折讓的依據）</summary>
public record ReceiptRejectionRow(
    int GoodsReceiptId, int PurchaseOrderId, int StoreId, DateTime ReceivedAt, string ReceivedBy,
    int IngredientId, string IngredientName, string Unit, decimal RejectedQty, string Reason, decimal RejectedAmount);

/// <summary>下單（建立或最後修改叫貨單）與收貨為同一人的收貨單</summary>
public record OrdererReceiptRow(int GoodsReceiptId, int PurchaseOrderId, int StoreId, DateTime ReceivedAt, string ReceivedBy);

/// <summary>
/// 收貨稽核（GET /api/reports/receipt-audit）。明細新的在前，各最多 <see cref="MaxRows"/> 筆；
/// 超過時對應的 ...Truncated 為 true，請縮短期間或指定門市
/// </summary>
public record ReceiptAuditResponse(
    int TotalReceipts, int ReceiptsWithRejection,
    List<ReceiptRejectionRow> Rejections, bool RejectionsTruncated,
    List<OrdererReceiptRow> ReceivedByOrderer, bool ReceivedByOrdererTruncated)
{
    public const int MaxRows = 500;
}

/// <param name="Quantity">計入的數量：一般是叫貨量；短收結案的單是實收量（最多算到叫貨量），Amount＝Quantity × 叫貨單價</param>
public record SplitFlagOrder(int PurchaseOrderId, DateTime SubmittedAt, string ApprovedBy, decimal Quantity, decimal Amount);

/// <summary>
/// 拆單標記（GET /api/reports/split-order-flags）：同一門市、同一食材，7 天內有多張店長自行核准的單，
/// 合計金額超過單張上限。只標記給老闆檢視，不阻擋（設計文件 3.2「事後」那一道）
/// </summary>
/// <param name="MaxOrderAmount">這些單送出時的單張上限中最高的一個（用最寬鬆的上限判斷，避免誤報）</param>
public record SplitOrderFlagsResponse(List<SplitOrderFlag> Flags, bool Truncated)
{
    public const int MaxGroups = 500;   // 超過時只回傳前 500 組並標記 Truncated，請縮短期間或指定門市
}

public record SplitOrderFlag(
    int StoreId, int IngredientId, string IngredientName, string Unit,
    DateTime FirstSubmittedAt, DateTime LastSubmittedAt, decimal TotalAmount, decimal MaxOrderAmount,
    List<SplitFlagOrder> Orders);
