using InventoryApi.Models;
using InventoryApi.Services;

namespace InventoryApi.Tests;

/// <summary>
/// 庫存標準量計算的單元測試（PR 2-3b）：不需要資料庫。
/// 建議叫貨量＝有效的最大庫存量 − 現有庫存 − 待核准 − 已核准在途；最大庫存量 0＝未設定，沒有建議量。
/// </summary>
public class StockLevelSnapshotTests
{
    private static Ingredient Cabbage(decimal stock, decimal safety, decimal max) =>
        new() { Id = 1, Name = "高麗菜", Unit = "g", Stock = stock, SafetyStock = safety, MaxStockQty = max };

    private static StockLevelCampaignItem CampaignItem(decimal safety, decimal max) => new()
    {
        IngredientId = 1, SafetyStock = safety, MaxStockQty = max,
        Campaign = new StockLevelCampaign { Id = 7, Name = "尾牙" },
    };

    [Fact]
    public void 沒有活動時_套用平常值()
    {
        var s = StockLevelSnapshot.Create(Cabbage(stock: 1000, safety: 500, max: 5000), activeItem: null, pendingQty: 0, inTransitQty: 0);

        Assert.Equal((500m, 5000m, (int?)null, (string?)null), (s.SafetyStock, s.MaxStockQty, s.CampaignId, s.CampaignName));
        Assert.Equal(4000m, s.SuggestedOrderQty);
    }

    [Fact]
    public void 活動期間_套用活動的安全庫存與最大庫存量()
    {
        var s = StockLevelSnapshot.Create(Cabbage(stock: 1000, safety: 500, max: 5000), CampaignItem(safety: 2000, max: 8000), 0, 0);

        Assert.Equal((2000m, 8000m, (int?)7, "尾牙"), (s.SafetyStock, s.MaxStockQty, s.CampaignId, s.CampaignName));
        Assert.Equal(7000m, s.SuggestedOrderQty);
        Assert.True(s.BelowSafetyStock);
    }

    [Fact]
    public void 建議叫貨量扣除待核准與已核准在途()
    {
        var s = StockLevelSnapshot.Create(Cabbage(stock: 1000, safety: 0, max: 10000), null, pendingQty: 1000, inTransitQty: 3000);

        Assert.Equal((1000m, 3000m), (s.PendingQty, s.InTransitQty));
        Assert.Equal(5000m, s.SuggestedOrderQty);
    }

    [Theory]
    [InlineData(6000, 0, 0)]       // 現有庫存已超過最大庫存量
    [InlineData(1000, 3000, 2000)] // 未到貨的量加上去已超過
    public void 建議叫貨量不會是負數(decimal stock, decimal pending, decimal inTransit)
    {
        var s = StockLevelSnapshot.Create(Cabbage(stock, safety: 0, max: 5000), null, pending, inTransit);

        Assert.Equal(0m, s.SuggestedOrderQty);
    }

    [Fact]
    public void 沒有設定最大庫存量時_沒有建議叫貨量()
    {
        var s = StockLevelSnapshot.Create(Cabbage(stock: 100, safety: 500, max: 0), null, 0, 0);

        Assert.Null(s.SuggestedOrderQty);
        Assert.True(s.BelowSafetyStock);
    }

    [Fact]
    public void 庫存等於安全庫存時_不算低於安全庫存()
    {
        var s = StockLevelSnapshot.Create(Cabbage(stock: 500, safety: 500, max: 0), null, 0, 0);

        Assert.False(s.BelowSafetyStock);
    }
}
