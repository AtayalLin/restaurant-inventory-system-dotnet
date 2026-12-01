using InventoryApi.Dtos;
using InventoryApi.Models;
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
            new PurchaseOrderRequest { Lines = [Line(3000)] }, HeadStoreId, ManagerUserId, byOwner: false));
        var first = await RunAsync(clock, s => s.UpdateAsync(created.Id,
            new PurchaseOrderUpdateRequest { Lines = [Line(4000)], RowVersion = created.RowVersion }, HeadStoreId, ManagerUserId, byOwner: false));
        var second = await RunAsync(clock, s => s.UpdateAsync(created.Id,
            new PurchaseOrderUpdateRequest { Lines = [Line(9000)], RowVersion = first.RowVersion }, HeadStoreId, ManagerUserId, byOwner: false));

        Assert.NotEqual(created.RowVersion, first.RowVersion);
        Assert.NotEqual(first.RowVersion, second.RowVersion);
    }

    [Fact]
    public async Task 上週建立本週才改大的單_計入本週累計_不能繞過每週上限()
    {
        // 單張上限 500、每週上限 800。店長在週日建兩張 1 元的小單，週一再把兩張都改成 500 元。
        // 若以「建單時間」歸週，週一修改時另一張單算在上週，本週累計都是 0，兩張都會變成店長可核准
        var (storeId, _) = await TestStores.CreateStoreWithManagerAsync(fx);
        var ingredientId = await CreateIngredientAsync(storeId, unitCost: 1);
        await AddPolicyAsync(storeId, maxOrder: 500, maxWeekly: 800);
        var sunday = new FixedTimeProvider(new DateTimeOffset(2026, 12, 6, 4, 0, 0, TimeSpan.Zero));   // 台灣 12/6（日）12:00
        var monday = new FixedTimeProvider(new DateTimeOffset(2026, 12, 7, 4, 0, 0, TimeSpan.Zero));   // 台灣 12/7（一）12:00

        var a = await RunAsync(sunday, s => s.CreateAsync(Request(ingredientId, 1), storeId, ManagerUserId, byOwner: false));
        var b = await RunAsync(sunday, s => s.CreateAsync(Request(ingredientId, 1), storeId, ManagerUserId, byOwner: false));
        var a2 = await RunAsync(monday, s => s.UpdateAsync(a.Id, Update(ingredientId, 500, a.RowVersion), storeId, ManagerUserId, byOwner: false));
        var b2 = await RunAsync(monday, s => s.UpdateAsync(b.Id, Update(ingredientId, 500, b.RowVersion), storeId, ManagerUserId, byOwner: false));

        Assert.Equal(ApprovalLevel.Manager, a2.ApprovalLevel);
        Assert.Equal(ApprovalLevel.Owner, b2.ApprovalLevel);   // 本週累計 500 + 500 = 1,000，超過 800
    }

    // ---------- 測試輔助 ----------

    private static PurchaseOrderRequest Request(int ingredientId, decimal quantity) =>
        new() { Lines = [new() { IngredientId = ingredientId, Quantity = quantity }] };

    private static PurchaseOrderUpdateRequest Update(int ingredientId, decimal quantity, byte[] rowVersion) =>
        new() { Lines = [new() { IngredientId = ingredientId, Quantity = quantity }], RowVersion = rowVersion };

    private async Task<int> CreateIngredientAsync(int storeId, decimal unitCost)
    {
        await using var db = fx.CreateContext();
        var ingredient = new Ingredient { StoreId = storeId, Name = $"牛肉-{Guid.NewGuid():N}"[..20], Unit = "g", UnitCost = unitCost };
        db.Ingredients.Add(ingredient);
        await db.SaveChangesAsync();
        return ingredient.Id;
    }

    private async Task AddPolicyAsync(int storeId, decimal maxOrder, decimal? maxWeekly)
    {
        await using var db = fx.CreateContext();
        db.ApprovalPolicies.Add(new StoreApprovalPolicy
        {
            StoreId = storeId, MaxOrderAmount = maxOrder, MaxWeeklyAmount = maxWeekly,
            CreatedByUserId = 1, CreatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();
    }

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
