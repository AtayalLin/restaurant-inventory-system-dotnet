using InventoryApi.Services;

namespace InventoryApi.Tests;

/// <summary>
/// 台灣時間換算的單元測試（PR 2-5 報表用）：不需要資料庫。
/// 資料庫存 UTC，報表以台灣日期查詢：台灣的 12/1 是 UTC 11/30 16:00 到 12/1 16:00。
/// </summary>
public class TaipeiCalendarTests
{
    [Fact]
    public void 台灣日期區間換成UTC_從前一天16點開始_到最後一天16點之前()
    {
        var (start, end) = TaipeiCalendar.DayRangeUtc(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 2));

        Assert.Equal(new DateTime(2026, 11, 30, 16, 0, 0, DateTimeKind.Utc), start);
        Assert.Equal(new DateTime(2026, 12, 2, 16, 0, 0, DateTimeKind.Utc), end);   // 不含：[start, end)
        Assert.Equal(DateTimeKind.Utc, start.Kind);
    }

    [Theory]
    [InlineData("2026-11-30T15:59:59Z", "2026-11-30")]   // 台灣 11/30 23:59:59
    [InlineData("2026-11-30T16:00:00Z", "2026-12-01")]   // 台灣 12/1 00:00：UTC 還是 11/30，台灣已經是隔天
    [InlineData("2026-12-01T03:00:00Z", "2026-12-01")]
    public void UTC時間對應的台灣日期(string utc, string taipeiDate)
    {
        var time = DateTime.Parse(utc, null, System.Globalization.DateTimeStyles.AdjustToUniversal);

        Assert.Equal(DateOnly.Parse(taipeiDate), TaipeiCalendar.ToTaipeiDate(time));
    }
}
