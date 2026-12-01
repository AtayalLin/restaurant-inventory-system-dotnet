using InventoryApi.Dtos;
using InventoryApi.Services;

namespace InventoryApi.Tests;

/// <summary>
/// 叫貨單 Service 的測試：需要控制時間的情境（以固定時間的 TimeProvider 取代系統時間）。
/// </summary>
[Collection(DatabaseCollection.Name)]
public class PurchaseOrderServiceTests(DatabaseFixture fx)
{
    private const int HeadStoreId = 1;
    private const int ManagerUserId = 2;
    private const int Cabbage = 1;

    [Fact]
    public async Task 同一時間點連續修改兩次_版本號每次都會前進()
    {
        // 時間固定：第二次修改時「修改時間、修改者、狀態、備註」都和第一次相同，只有品項數量不同。
        // 若叫貨單列本身沒有被 UPDATE，版本號就不會前進，老闆拿舊版本號仍能核准到新數量
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero));

        var created = await RunAsync(clock, s => s.CreateAsync(
            new PurchaseOrderRequest { Lines = [Line(3000)] }, HeadStoreId, ManagerUserId));
        var first = await RunAsync(clock, s => s.UpdateAsync(created.Id,
            new PurchaseOrderUpdateRequest { Lines = [Line(4000)], RowVersion = created.RowVersion }, HeadStoreId, ManagerUserId));
        var second = await RunAsync(clock, s => s.UpdateAsync(created.Id,
            new PurchaseOrderUpdateRequest { Lines = [Line(9000)], RowVersion = first.RowVersion }, HeadStoreId, ManagerUserId));

        Assert.NotEqual(created.RowVersion, first.RowVersion);
        Assert.NotEqual(first.RowVersion, second.RowVersion);
    }

    // ---------- 測試輔助 ----------

    /// <summary>永遠回傳同一個時間的 TimeProvider（程式透過 TimeProvider 取得時間，測試才能控制）</summary>
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static PurchaseOrderLineRequest Line(decimal quantity) => new() { IngredientId = Cabbage, Quantity = quantity };

    /// <summary>每次操作使用新的 DbContext（模擬不同的 HTTP 請求），並確認操作成功</summary>
    private async Task<Models.PurchaseOrder> RunAsync(TimeProvider clock,
        Func<PurchaseOrderService, Task<ServiceResult<Models.PurchaseOrder>>> action)
    {
        await using var db = fx.CreateContext();
        var result = await action(new PurchaseOrderService(db, clock));
        Assert.Equal(ResultStatus.Success, result.Status);
        return result.Value!;
    }
}
