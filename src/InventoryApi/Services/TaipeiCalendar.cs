namespace InventoryApi.Services;

/// <summary>
/// 台灣時間的日期與週計算。資料庫一律存 UTC，「今天」「本週」這類業務判斷要換算成台灣時間。
/// </summary>
/// <remarks>
/// 直接使用固定的 UTC+8，而不是查作業系統的時區資料：台灣沒有夏令時間，
/// 而時區名稱在 Windows 與 Linux（Docker）上不同，固定位移可以避免部署環境的差異。
/// </remarks>
public static class TaipeiCalendar
{
    public static readonly TimeSpan Offset = TimeSpan.FromHours(8);

    /// <summary>UTC 時間對應的台灣日期</summary>
    public static DateOnly ToTaipeiDate(DateTime utc) => DateOnly.FromDateTime(utc + Offset);

    /// <summary>
    /// 台灣日期區間（含頭尾）換成 UTC 範圍 [StartUtc, EndUtc)，報表查詢用。
    /// 例如台灣 12/1～12/2 ＝ UTC 11/30 16:00 ～ 12/2 16:00（不含）。
    /// 查詢時直接比較 CreatedAt 與這兩個值，而不是在欄位上套用換算函式：欄位上的函式會讓索引用不到。
    /// （報表用的索引在 PR 2-7 加入，並附上加索引前後的執行計畫比較）
    /// </summary>
    public static (DateTime StartUtc, DateTime EndUtc) DayRangeUtc(DateOnly from, DateOnly to)
    {
        var start = DateTime.SpecifyKind(from.ToDateTime(TimeOnly.MinValue) - Offset, DateTimeKind.Utc);
        var end = DateTime.SpecifyKind(to.AddDays(1).ToDateTime(TimeOnly.MinValue) - Offset, DateTimeKind.Utc);
        return (start, end);
    }

    /// <summary>
    /// 台灣時間的「本週」範圍，以 UTC 表示：[週一 00:00, 下週一 00:00)。週一為一週的開始（ISO 8601）
    /// </summary>
    public static (DateTime StartUtc, DateTime EndUtc) WeekRangeUtc(DateTime utc)
    {
        var date = ToTaipeiDate(utc);
        // DayOfWeek 的週日是 0；換算成「距離週一幾天」：週一 0、週二 1 …週日 6
        var daysSinceMonday = ((int)date.DayOfWeek + 6) % 7;
        var monday = date.AddDays(-daysSinceMonday);

        // 台灣週一 00:00 換回 UTC：減去 8 小時
        var startUtc = DateTime.SpecifyKind(monday.ToDateTime(TimeOnly.MinValue) - Offset, DateTimeKind.Utc);
        return (startUtc, startUtc.AddDays(7));
    }
}
