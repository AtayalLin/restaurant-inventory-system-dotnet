using System.ComponentModel.DataAnnotations;
using InventoryApi.Models;
using InventoryApi.Services;

namespace InventoryApi.Dtos;

/// <summary>系統設定（GET /api/settings 與修改後的回應）</summary>
/// <param name="TargetPrimeCostPercent">主要成本目標＝食材＋人事（計算出來的，不能單獨設定）</param>
/// <param name="Customizations">和目前規模、業態的建議值不同的項目（欄位名稱），前端用來標示「已自訂」</param>
public record SettingsResponse(
    string Scale, string BusinessType, bool OwnerCanCreatePurchaseOrders,
    string ReportingPeriod, DateOnly? PeriodAnchorDate,
    decimal TargetFoodCostPercent, decimal TargetLaborCostPercent, decimal TargetPrimeCostPercent,
    bool RequireSeparateCountConfirmer, decimal CountVarianceApprovalPercent,
    decimal FoodVarianceAlertPercent, bool RequireFullCountToClose,
    IReadOnlyList<string> Customizations)
{
    public static SettingsResponse From(SystemSetting s) => new(
        s.Scale.ToString(), s.BusinessType.ToString(), s.OwnerCanCreatePurchaseOrders,
        s.ReportingPeriod.ToString(), s.PeriodAnchorDate,
        s.TargetFoodCostPercent, s.TargetLaborCostPercent, s.TargetFoodCostPercent + s.TargetLaborCostPercent,
        s.RequireSeparateCountConfirmer, s.CountVarianceApprovalPercent,
        s.FoodVarianceAlertPercent, s.RequireFullCountToClose,
        RestaurantPresets.Customizations(s));
}

/// <summary>
/// 修改系統設定（PUT /api/settings）：只改有送的項目，沒送的維持原值；至少要送一項。
/// 每一項都是「明確的值」：不會因為漏送而被當成 false 或 0，悄悄改掉設定
/// </summary>
public class SettingsRequest : IValidatableObject
{
    public bool? OwnerCanCreatePurchaseOrders { get; set; }

    [AllowedValues(null, nameof(ReportingPeriodType.CalendarMonth), nameof(ReportingPeriodType.FourWeekPeriods),
        ErrorMessage = "reportingPeriod 只能是 CalendarMonth（自然月）或 FourWeekPeriods（13 期）")]
    public string? ReportingPeriod { get; set; }

    /// <summary>13 期的起始日（台灣日期，2000～2100 年）</summary>
    public DateOnly? PeriodAnchorDate { get; set; }

    // 用 decimal 版本的 Range：int 版本會先把 100.4 四捨五入成 100 再比較，讓超出範圍的值通過驗證
    [Range(typeof(decimal), "0", "100", ErrorMessage = "食材成本率目標必須在 0～100 之間"), DecimalPlaces(1)]
    public decimal? TargetFoodCostPercent { get; set; }

    [Range(typeof(decimal), "0", "100", ErrorMessage = "人事成本率目標必須在 0～100 之間"), DecimalPlaces(1)]
    public decimal? TargetLaborCostPercent { get; set; }

    /// <summary>盤點的人不能自己確認（PR 2-11）</summary>
    public bool? RequireSeparateCountConfirmer { get; set; }

    /// <summary>盤點差異的門檻（%）：0＝不設門檻（PR 2-11）</summary>
    [Range(typeof(decimal), "0", "100", ErrorMessage = "盤點差異門檻必須在 0～100 之間（0＝不設門檻）"), DecimalPlaces(1)]
    public decimal? CountVarianceApprovalPercent { get; set; }

    /// <summary>食材差異的提醒門檻（%）：0＝不設（PR 2-12）</summary>
    [Range(typeof(decimal), "0", "100", ErrorMessage = "食材差異提醒門檻必須在 0～100 之間（0＝不設）"), DecimalPlaces(1)]
    public decimal? FoodVarianceAlertPercent { get; set; }

    /// <summary>期末沒有全盤不能結算（PR 2-12）</summary>
    public bool? RequireFullCountToClose { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (OwnerCanCreatePurchaseOrders is null && ReportingPeriod is null && PeriodAnchorDate is null
            && TargetFoodCostPercent is null && TargetLaborCostPercent is null
            && RequireSeparateCountConfirmer is null && CountVarianceApprovalPercent is null
            && FoodVarianceAlertPercent is null && RequireFullCountToClose is null)
            yield return new ValidationResult("請至少提供一項要修改的設定");
        if (PeriodAnchorDate is { } anchor && (anchor.Year < ReportingCalendar.MinYear || anchor.Year > ReportingCalendar.MaxYear))
            yield return new ValidationResult($"periodAnchorDate 必須在 {ReportingCalendar.MinYear}～{ReportingCalendar.MaxYear} 年之間",
                [nameof(PeriodAnchorDate)]);
    }
}

/// <summary>
/// 套用規模與業態的建議值（POST /api/settings/preset）：老闆可不可以建單、成本目標值回到建議值；
/// 報表期間和規模、業態無關，不會被重設
/// </summary>
public class SettingsPresetRequest
{
    [Required(ErrorMessage = "請提供 scale（餐廳規模）")]
    [AllowedValues(nameof(RestaurantScale.SingleStore), nameof(RestaurantScale.MultiStore), nameof(RestaurantScale.Chain),
        ErrorMessage = "scale 只能是 SingleStore（單店）、MultiStore（中型）或 Chain（大型連鎖）")]
    public string? Scale { get; set; }

    [Required(ErrorMessage = "請提供 businessType（業態）")]
    [AllowedValues(nameof(Models.BusinessType.QuickService), nameof(Models.BusinessType.Beverage), nameof(Models.BusinessType.FullService), nameof(Models.BusinessType.Buffet),
        ErrorMessage = "businessType 只能是 QuickService（速食）、Beverage（飲料）、FullService（正餐）或 Buffet（吃到飽）")]
    public string? BusinessType { get; set; }
}

/// <summary>報表期間（GET /api/reporting-periods）：台灣日期，含頭尾</summary>
public record ReportingPeriodResponse(string Name, DateOnly Start, DateOnly End)
{
    public static ReportingPeriodResponse From(ReportingPeriod p) => new(p.Name, p.Start, p.End);
}
