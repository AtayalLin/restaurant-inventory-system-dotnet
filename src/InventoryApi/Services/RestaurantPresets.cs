using InventoryApi.Models;

namespace InventoryApi.Services;

/// <summary>
/// 依「規模」與「業態」產生系統設定的建議值（PR 2-9，設計文件 3.9 節）。純邏輯，不碰資料庫。
/// </summary>
/// <remarks>
/// <para>規模 → 流程：大型連鎖的總部只定規則與核准，老闆不建單（3.7 節）。</para>
/// <para>
/// 業態 → 成本目標值（只是預設，餐廳應依自己過去的數字調整）：
/// - 速食：食材 29%、人事 27%（加拿大 2021 餐飲基準：速食食材 28.5%、人事 26.9%；Restaurant365：速食主要成本 55%～60%）
/// - 正餐：食材 30%、人事 30%（同一份基準：正餐 30.3%、29.4%；Restaurant365：正餐主要成本低於 65%）
/// - 飲料：食材 22%（台灣飲料店約 18%～25% 的中間值）；沒有找到飲料店的人事比例，沿用速食的 27%
/// - 吃到飽：食材 38%（台灣吃到飽可達 40%）；人事 22%（自助式的人力較少；讓主要成本維持在業界 60% 左右，屬於推估）
/// </para>
/// <para>
/// 規模 → 盤點（PR 2-11）：大型連鎖要求盤點的人不能自己確認、差異超過 2% 要老闆確認（業界常說實際與理論差異在營業額的 2% 以內算控管良好；
/// 這裡借用同一個數字當盤點差異的起點，屬於預設值，可以調整）；單店、中型人手不足，只標記、不設門檻。
/// </para>
/// <para>報表期間一律預設自然月：台灣的上市櫃公司依證券交易法每月公告營收，營業稅也以月為單位，連鎖也多以月看報表；需要 13 期的連鎖再自己切換。</para>
/// </remarks>
public static class RestaurantPresets
{
    /// <summary>建議值（不含規模與業態本身）</summary>
    public record Values(bool OwnerCanCreatePurchaseOrders, ReportingPeriodType ReportingPeriod, DateOnly? PeriodAnchorDate,
        decimal TargetFoodCostPercent, decimal TargetLaborCostPercent,
        bool RequireSeparateCountConfirmer, decimal CountVarianceApprovalPercent,
        decimal FoodVarianceAlertPercent, bool RequireFullCountToClose);

    public static Values For(RestaurantScale scale, BusinessType businessType)
    {
        var (food, labor) = businessType switch
        {
            BusinessType.QuickService => (29m, 27m),
            BusinessType.Beverage => (22m, 27m),
            BusinessType.FullService => (30m, 30m),
            BusinessType.Buffet => (38m, 22m),
            _ => throw new ArgumentOutOfRangeException(nameof(businessType)),
        };
        return new Values(
            OwnerCanCreatePurchaseOrders: scale != RestaurantScale.Chain,
            ReportingPeriod: ReportingPeriodType.CalendarMonth,
            PeriodAnchorDate: null,
            TargetFoodCostPercent: food,
            TargetLaborCostPercent: labor,
            // 盤點（PR 2-11）：大型連鎖要求盤點與確認分開、差異超過 2% 要老闆確認；單店、中型只標記、不設門檻
            RequireSeparateCountConfirmer: scale == RestaurantScale.Chain,
            CountVarianceApprovalPercent: scale == RestaurantScale.Chain ? 2.0m : 0m,
            // 差異報表（PR 2-12）：中型、大型連鎖預設在差異超過營業額 2% 時提醒；單店不設。大型連鎖期末沒有全盤不能結算
            FoodVarianceAlertPercent: scale == RestaurantScale.SingleStore ? 0m : 2.0m,
            RequireFullCountToClose: scale == RestaurantScale.Chain);
    }

    /// <summary>
    /// 套用建議值：記下規模與業態，跟規模、業態有關的項目回到建議值。
    /// 報表期間不動：它和規模、業態無關（建議值永遠是自然月），已經在用 13 期的連鎖只是想換目標值時，不該連期間的切法都被改掉
    /// </summary>
    public static void Apply(SystemSetting setting, RestaurantScale scale, BusinessType businessType)
    {
        var values = For(scale, businessType);
        setting.Scale = scale;
        setting.BusinessType = businessType;
        setting.OwnerCanCreatePurchaseOrders = values.OwnerCanCreatePurchaseOrders;
        setting.TargetFoodCostPercent = values.TargetFoodCostPercent;
        setting.TargetLaborCostPercent = values.TargetLaborCostPercent;
        setting.RequireSeparateCountConfirmer = values.RequireSeparateCountConfirmer;
        setting.CountVarianceApprovalPercent = values.CountVarianceApprovalPercent;
        setting.FoodVarianceAlertPercent = values.FoodVarianceAlertPercent;
        setting.RequireFullCountToClose = values.RequireFullCountToClose;
    }

    /// <summary>
    /// 和建議值不同的項目（名稱與 API 欄位相同）：前端用來標示「已自訂」，老闆看得出哪些是自己改過的
    /// </summary>
    public static IReadOnlyList<string> Customizations(SystemSetting setting)
    {
        var values = For(setting.Scale, setting.BusinessType);
        var changed = new List<string>();
        if (setting.OwnerCanCreatePurchaseOrders != values.OwnerCanCreatePurchaseOrders) changed.Add("ownerCanCreatePurchaseOrders");
        // 13 期的起始日屬於「報表期間」這一項：改用 13 期只算一項自訂；仍是自然月卻設了起始日（例如先設好、之後再切換）才單獨列出
        if (setting.ReportingPeriod != values.ReportingPeriod) changed.Add("reportingPeriod");
        else if (setting.PeriodAnchorDate != values.PeriodAnchorDate) changed.Add("periodAnchorDate");
        if (setting.TargetFoodCostPercent != values.TargetFoodCostPercent) changed.Add("targetFoodCostPercent");
        if (setting.TargetLaborCostPercent != values.TargetLaborCostPercent) changed.Add("targetLaborCostPercent");
        if (setting.RequireSeparateCountConfirmer != values.RequireSeparateCountConfirmer) changed.Add("requireSeparateCountConfirmer");
        if (setting.CountVarianceApprovalPercent != values.CountVarianceApprovalPercent) changed.Add("countVarianceApprovalPercent");
        if (setting.FoodVarianceAlertPercent != values.FoodVarianceAlertPercent) changed.Add("foodVarianceAlertPercent");
        if (setting.RequireFullCountToClose != values.RequireFullCountToClose) changed.Add("requireFullCountToClose");
        return changed;
    }
}
