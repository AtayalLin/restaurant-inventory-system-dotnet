using InventoryApi.Data;

namespace InventoryApi.Tests;

/// <summary>
/// 門市鎖（StoreLock）的測試：同一家門市的同一種操作會依序執行；等不到鎖時要丟出可辨識的例外（API 轉成 503）。
/// </summary>
[Collection(DatabaseCollection.Name)]
public class StoreLockTests(DatabaseFixture fx)
{
    [Fact]
    public async Task 同一門市的鎖被占用時_等到逾時丟出StoreBusyException()
    {
        await using var holderDb = fx.CreateContext();
        await using var waiterDb = fx.CreateContext();
        var operation = $"test-{Guid.NewGuid():N}";   // 每次使用不同的操作名稱，不影響其他測試

        await using var holder = await StoreLock.BeginAsync(holderDb, operation, [1]);   // 第一個請求拿到鎖，還沒結束

        // 第二個請求等不到鎖：等 0.2 秒後放棄，丟出可辨識的例外，而不是一般的錯誤（否則 API 會回 500）
        await Assert.ThrowsAsync<StoreBusyException>(() =>
            StoreLock.BeginAsync(waiterDb, operation, [1], TimeSpan.FromMilliseconds(200)));
    }

    [Fact]
    public async Task 不同門市的鎖互不影響()
    {
        await using var storeA = fx.CreateContext();
        await using var storeB = fx.CreateContext();
        var operation = $"test-{Guid.NewGuid():N}";

        await using var lockA = await StoreLock.BeginAsync(storeA, operation, [1]);
        await using var lockB = await StoreLock.BeginAsync(storeB, operation, [2], TimeSpan.FromMilliseconds(200));

        Assert.NotNull(lockB);   // 門市 1 被鎖住，不影響門市 2
    }

    [Fact]
    public async Task 交易結束後鎖自動釋放()
    {
        await using var firstDb = fx.CreateContext();
        await using var secondDb = fx.CreateContext();
        var operation = $"test-{Guid.NewGuid():N}";

        await using (var first = await StoreLock.BeginAsync(firstDb, operation, [1]))
        {
            // 離開區塊時 Dispose：交易回滾，鎖跟著釋放（不需要手動解鎖，發生例外時也不會忘記）
        }
        await using var second = await StoreLock.BeginAsync(secondDb, operation, [1], TimeSpan.FromMilliseconds(200));

        Assert.NotNull(second);
    }
}
