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
/// <param name="AdjustedQty">期間內手動調整庫存的合計（負數＝調少，例如盤點短少）。進貨 − 理論用量 ＋ 調整 ＝ 庫存變化</param>
/// <param name="TheoreticalCost">理論成本＝Σ（每次出餐的用量 × 當時的食材單價）；與商品銷售排行的食材成本使用相同的基準</param>
public record ConsumptionRow(
    int IngredientId, int StoreId, string Name, string Unit,
    decimal TheoreticalUsage, decimal ReceivedQty, decimal AdjustedQty, decimal TheoreticalCost);

/// <summary>
/// 低庫存清單的一列（GET /api/reports/low-stock）：今天有效的安全庫存（活動期間是活動的值）以下的食材。
/// 只有數量、沒有金額，員工也看得到（現場人員需要知道該補什麼）
/// </summary>
public record LowStockRow(
    int IngredientId, int StoreId, string Name, string Unit,
    decimal Stock, decimal SafetyStock, decimal MaxStockQty,
    decimal PendingQty, decimal InTransitQty, decimal? SuggestedOrderQty, string? CampaignName);
