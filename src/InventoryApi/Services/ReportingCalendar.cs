using InventoryApi.Models;

namespace InventoryApi.Services;

/// <summary>一個報表期間（台灣日期，含頭尾）</summary>
public record ReportingPeriod(string Name, DateOnly Start, DateOnly End);

/// <summary>
/// 依系統設定把日期切成報表期間（PR 2-9）。純邏輯，不碰資料庫；之後的盤點、差異報表、損益表都依這裡的期間計算。
/// </summary>
/// <remarks>
/// <para>自然月：每個月一期。</para>
/// <para>
/// 13 期：從起始日開始每 28 天一期、每 13 期（364 天）一個年度。每期都在同一個星期幾開始，
/// 盤點也排在同一天，期與期的長度與星期組成一樣，才能公平比較（Restaurant365 的 13-4 期間）。
/// 年度名稱取「這個年度大部分的日子落在哪一年」（年度開始後第 182 天所在的年份）：
/// 起始日是 2025-12-29（星期一）時，年度幾乎都在 2026 年，叫「2026 年度」。
/// </para>
/// <para>
/// 已知限制：364 天的年度每年比日曆少 1 天（閏年 2 天），業界每 5～6 年補一個 53 週的年度；
/// 這裡不自動補，需要時由老闆設定新的起始日。
/// </para>
/// </remarks>
public static class ReportingCalendar
{
    public const int DaysPerPeriod = 28;
    public const int PeriodsPerYear = 13;

    /// <summary>
    /// 支援的年份範圍（與營運報表的期間驗證相同）。日期運算在 DateOnly 的上下限附近會溢位，
    /// API 先擋下這個範圍以外的日期，而不是回 500
    /// </summary>
    public const int MinYear = 2000, MaxYear = 2100;

    /// <summary>與 [from, to] 重疊的所有期間（依時間排序）</summary>
    public static List<ReportingPeriod> Between(SystemSetting setting, DateOnly from, DateOnly to)
    {
        var periods = new List<ReportingPeriod>();
        for (var period = Containing(setting, from); period.Start <= to; period = Containing(setting, period.End.AddDays(1)))
            periods.Add(period);
        return periods;
    }

    /// <summary>包含指定日期的期間</summary>
    public static ReportingPeriod Containing(SystemSetting setting, DateOnly date) => setting.ReportingPeriod switch
    {
        ReportingPeriodType.CalendarMonth => Month(date),
        ReportingPeriodType.FourWeekPeriods => FourWeek(
            setting.PeriodAnchorDate ?? throw new InvalidOperationException("13 期的報表期間沒有起始日"), date),
        _ => throw new InvalidOperationException($"未處理的報表期間：{setting.ReportingPeriod}"),
    };

    private static ReportingPeriod Month(DateOnly date)
    {
        var start = new DateOnly(date.Year, date.Month, 1);
        return new ReportingPeriod($"{date.Year} 年 {date.Month} 月", start, start.AddMonths(1).AddDays(-1));
    }

    private static ReportingPeriod FourWeek(DateOnly anchor, DateOnly date)
    {
        // 起始日之前的日期也算得出來（屬於上一個年度）：用向下取整，-1 天是第 -1 期，而不是第 0 期
        var index = FloorDiv(date.DayNumber - anchor.DayNumber, DaysPerPeriod);
        var yearIndex = FloorDiv(index, PeriodsPerYear);
        var yearStart = anchor.AddDays(yearIndex * PeriodsPerYear * DaysPerPeriod);
        var number = index - yearIndex * PeriodsPerYear + 1;
        var start = anchor.AddDays(index * DaysPerPeriod);
        return new ReportingPeriod($"{yearStart.AddDays(182).Year} 年度第 {number} 期", start, start.AddDays(DaysPerPeriod - 1));
    }

    private static int FloorDiv(int a, int b) => (int)Math.Floor((double)a / b);
}
