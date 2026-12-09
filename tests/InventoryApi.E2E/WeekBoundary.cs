using InventoryApi.Services;

namespace InventoryApi.E2E;

/// <summary>
/// 避開週界：涉及「本週累計」的情境會連續建立好幾張單，若剛好跨過台灣時間週一 00:00，
/// 前面的單算上週、後面的單算本週，累計就和預期不同，測試會偶爾失敗。
/// （與 tests/InventoryApi.Tests/WeekBoundary.cs 相同；兩個測試專案彼此不參考，各放一份）
/// </summary>
public static class WeekBoundary
{
    /// <summary>離週界不到 1 分鐘時，先等到週界之後再開始（一週只有一次，平常不會等待）</summary>
    public static async Task AvoidAsync()
    {
        var now = DateTime.UtcNow;   // 只讀一次：兩次讀取之間若剛好跨過週界，等待時間會變成負數
        var (_, weekEnd) = TaipeiCalendar.WeekRangeUtc(now);
        var remaining = weekEnd - now;
        if (remaining < TimeSpan.FromMinutes(1))
            await Task.Delay(remaining + TimeSpan.FromSeconds(1));   // remaining 一定大於 0（weekEnd 在 now 之後）
    }
}
