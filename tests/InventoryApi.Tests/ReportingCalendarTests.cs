using InventoryApi.Models;
using InventoryApi.Services;

namespace InventoryApi.Tests;

/// <summary>
/// 報表期間與規模、業態預設值的單元測試（PR 2-9）：純邏輯，不需要資料庫。
/// </summary>
public class ReportingCalendarTests
{
    private static SystemSetting FourWeek(string anchor) => new()
    {
        ReportingPeriod = ReportingPeriodType.FourWeekPeriods,
        PeriodAnchorDate = DateOnly.Parse(anchor),
    };

    [Fact]
    public void 自然月_閏年的2月有29天()
    {
        var period = ReportingCalendar.Containing(new SystemSetting(), new DateOnly(2028, 2, 15));

        Assert.Equal(("2028 年 2 月", new DateOnly(2028, 2, 1), new DateOnly(2028, 2, 29)), (period.Name, period.Start, period.End));
    }

    [Fact]
    public void 十三期_起始日在12月底時_年度以大部分日子所在的年份命名()
    {
        // 2025-12-29 是星期一：這個年度只有 3 天在 2025 年，其餘都在 2026 年，應該叫「2026 年度」
        var period = ReportingCalendar.Containing(FourWeek("2025-12-29"), new DateOnly(2026, 1, 10));

        Assert.Equal(("2026 年度第 1 期", new DateOnly(2025, 12, 29), new DateOnly(2026, 1, 25)), (period.Name, period.Start, period.End));
    }

    [Fact]
    public void 十三期_每期28天_同一個星期幾開始_第13期之後換年度()
    {
        var setting = FourWeek("2026-01-05");

        var periods = ReportingCalendar.Between(setting, new DateOnly(2026, 1, 5), new DateOnly(2027, 1, 4));

        Assert.Equal(14, periods.Count);   // 第 1～13 期，加上下一個年度的第 1 期
        Assert.All(periods, p => Assert.Equal(27, p.End.DayNumber - p.Start.DayNumber));
        Assert.All(periods, p => Assert.Equal(DayOfWeek.Monday, p.Start.DayOfWeek));
        Assert.Equal("2026 年度第 13 期", periods[12].Name);
        Assert.Equal("2027 年度第 1 期", periods[13].Name);
        Assert.All(periods.Zip(periods.Skip(1)), pair => Assert.Equal(pair.First.End.AddDays(1), pair.Second.Start));   // 沒有空隙或重疊
    }

    [Fact]
    public void 十三期_起始日之前好幾期_仍然正確往回推()
    {
        // 起始日前 30 天：屬於上一個年度的第 12 期（-28 天是第 13 期的開始，-56 天是第 12 期的開始）
        var period = ReportingCalendar.Containing(FourWeek("2026-01-05"), new DateOnly(2025, 12, 6));

        Assert.Equal(("2025 年度第 12 期", new DateOnly(2025, 11, 10), new DateOnly(2025, 12, 7)), (period.Name, period.Start, period.End));
    }

    [Theory]
    [InlineData(RestaurantScale.SingleStore, true)]
    [InlineData(RestaurantScale.MultiStore, true)]
    [InlineData(RestaurantScale.Chain, false)]
    public void 預設值_只有大型連鎖的老闆不建單(RestaurantScale scale, bool ownerCanCreate)
    {
        Assert.Equal(ownerCanCreate, RestaurantPresets.For(scale, BusinessType.FullService).OwnerCanCreatePurchaseOrders);
    }

    [Theory]
    [InlineData(BusinessType.QuickService, 29, 27)]
    [InlineData(BusinessType.Beverage, 22, 27)]
    [InlineData(BusinessType.FullService, 30, 30)]
    [InlineData(BusinessType.Buffet, 38, 22)]
    public void 預設值_成本目標依業態(BusinessType type, decimal food, decimal labor)
    {
        var values = RestaurantPresets.For(RestaurantScale.SingleStore, type);

        Assert.Equal((food, labor), (values.TargetFoodCostPercent, values.TargetLaborCostPercent));
    }

    [Fact]
    public void 自訂項目_每一項和建議值不同都會列出()
    {
        var setting = new SystemSetting();
        RestaurantPresets.Apply(setting, RestaurantScale.MultiStore, BusinessType.Buffet);
        Assert.Empty(RestaurantPresets.Customizations(setting));

        setting.OwnerCanCreatePurchaseOrders = false;
        setting.ReportingPeriod = ReportingPeriodType.FourWeekPeriods;
        setting.PeriodAnchorDate = new DateOnly(2026, 1, 5);
        setting.TargetFoodCostPercent = 40m;
        setting.TargetLaborCostPercent = 20m;

        Assert.Equal(   // 13 期的起始日屬於「報表期間」這一項，不另外列出
            ["ownerCanCreatePurchaseOrders", "reportingPeriod", "targetFoodCostPercent", "targetLaborCostPercent"],
            RestaurantPresets.Customizations(setting));

        setting.ReportingPeriod = ReportingPeriodType.CalendarMonth;   // 仍是自然月卻設了起始日：單獨列出
        Assert.Contains("periodAnchorDate", RestaurantPresets.Customizations(setting));
    }

    [Fact]
    public void 模型的初始值就是單店正餐的建議值()
    {
        // 設定那一筆不存在時，API 用模型的初始值；改了建議值卻沒改初始值，誤刪後的預設就會不一致
        var model = new SystemSetting();
        var preset = RestaurantPresets.For(RestaurantScale.SingleStore, BusinessType.FullService);

        Assert.Equal((RestaurantScale.SingleStore, BusinessType.FullService), (model.Scale, model.BusinessType));
        Assert.Equal(
            (preset.OwnerCanCreatePurchaseOrders, preset.ReportingPeriod, preset.PeriodAnchorDate, preset.TargetFoodCostPercent, preset.TargetLaborCostPercent,
             preset.RequireSeparateCountConfirmer, preset.CountVarianceApprovalPercent, preset.FoodVarianceAlertPercent, preset.RequireFullCountToClose),
            (model.OwnerCanCreatePurchaseOrders, model.ReportingPeriod, model.PeriodAnchorDate, model.TargetFoodCostPercent, model.TargetLaborCostPercent,
             model.RequireSeparateCountConfirmer, model.CountVarianceApprovalPercent, model.FoodVarianceAlertPercent, model.RequireFullCountToClose));
        Assert.Empty(RestaurantPresets.Customizations(model));
    }

    [Fact]
    public void 套用建議值不會重設報表期間()
    {
        var setting = new SystemSetting { ReportingPeriod = ReportingPeriodType.FourWeekPeriods, PeriodAnchorDate = new DateOnly(2026, 1, 5) };

        RestaurantPresets.Apply(setting, RestaurantScale.Chain, BusinessType.QuickService);

        Assert.Equal((ReportingPeriodType.FourWeekPeriods, (DateOnly?)new DateOnly(2026, 1, 5)), (setting.ReportingPeriod, setting.PeriodAnchorDate));
        Assert.Equal((false, 29m), (setting.OwnerCanCreatePurchaseOrders, setting.TargetFoodCostPercent));
    }
}
