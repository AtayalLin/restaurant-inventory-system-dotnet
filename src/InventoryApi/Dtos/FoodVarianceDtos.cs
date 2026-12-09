using System.ComponentModel.DataAnnotations;

namespace InventoryApi.Dtos;

/// <summary>
/// 實際 vs 理論食材差異的一列（每項食材，PR 2-12）。數量都是「用掉」為正：
/// 實際用量 ＝ 期初 ＋ 進貨 ＋ 手動調整 − 期末 ＝ 理論用量 ＋ 已登記損耗 ＋ 無法解釋的差異
/// </summary>
/// <param name="TheoreticalQty">出餐依配方應該用掉的量</param>
/// <param name="WasteQty">已登記的損耗（知道原因的損失）</param>
/// <param name="UnexplainedQty">盤點短少（盤點差異的相反數；正數＝短少）：份量不準、遺失、收貨錯誤等</param>
public record FoodVarianceRow(
    int IngredientId, string Name, string Unit,
    decimal OpeningQty, decimal PurchasedQty, decimal AdjustedQty, decimal ClosingQty,
    decimal TheoreticalQty, decimal WasteQty, decimal UnexplainedQty, decimal ActualQty,
    decimal TheoreticalCost, decimal WasteCost, decimal UnexplainedCost, decimal ActualCost);

/// <summary>結算資訊（已結算時才有）</summary>
public record PeriodClosingInfo(int Id, DateOnly PeriodStart, DateOnly PeriodEnd, UserStamp ClosedBy);

/// <summary>
/// 實際 vs 理論食材差異報表（GET /api/reports/food-variance，PR 2-12）。
/// 已結算的期間回傳結算當下的快照（Closed 有值），之後補登的資料不會改變它
/// </summary>
/// <param name="VariancePercent">（實際 − 理論）占營業額 %</param>
/// <param name="VarianceAlert">差異超過提醒門檻（門檻 0＝不設，永遠 false）</param>
/// <param name="HasClosingFullCount">期末有全盤（期間最後 7 天內開始、已完成的全盤）</param>
public record FoodVarianceResponse(
    int StoreId, DateOnly From, DateOnly To, decimal Sales,
    decimal TheoreticalCost, decimal WasteCost, decimal UnexplainedCost, decimal ActualCost,
    decimal? TheoreticalFoodCostPercent, decimal? ActualFoodCostPercent, decimal? VariancePercent,
    decimal TargetFoodCostPercent, decimal VarianceAlertPercent, bool VarianceAlert,
    bool HasClosingFullCount, PeriodClosingInfo? Closed,
    List<FoodVarianceRow> Rows);

/// <summary>結算一個報表期間（POST /api/period-closings）</summary>
public class ClosePeriodRequest
{
    /// <summary>老闆要指定門市；店長一律用 Token 的門市</summary>
    public int? StoreId { get; set; }

    [Required(ErrorMessage = "請指定期間的第一天 periodStart（台灣日期）")]
    public DateOnly? PeriodStart { get; set; }
}
