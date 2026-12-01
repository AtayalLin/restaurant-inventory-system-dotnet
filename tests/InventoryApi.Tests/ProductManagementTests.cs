using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Tests;

/// <summary>
/// 商品與配方管理的整合測試（PR 2-1），透過真實 HTTP 請求驗證權限與業務規則。
///
/// 規則摘要（詳見 docs/phase2-purchasing-design.md 3.4 節）：
/// - 老闆（總部）建立的是「總部商品」：店長只能調整門市售價與上下架，不能改名稱、配方，也不能刪除
/// - 店長建立的是「店限定商品」：店長可以完整管理
/// - 下架的商品不能出餐；已有出餐紀錄的商品不能刪除，只能下架
///
/// 每個測試都自行建立商品（名稱加亂數），不修改種子商品，避免測試之間互相影響。
/// </summary>
[Collection(DatabaseCollection.Name)]
public class ProductManagementTests(DatabaseFixture db, ApiFactory api)
{
    private const int HeadStoreId = 1;
    private const int Cabbage = 1;          // 總店食材：高麗菜
    private const int Pork = 2;             // 總店食材：豬肉片
    private const int OtherStoreEgg = 101;  // 左營店食材：雞蛋
    private const int OtherStoreProductId = 101;

    // ==================== 新增 ====================

    [Fact]
    public async Task 老闆新增商品_必須指定門市_並成為總部商品()
    {
        var boss = await api.CreateClientAsAsync("boss");

        var withoutStore = await boss.PostAsJsonAsync("/api/products", NewProduct());
        var withStore = await boss.PostAsJsonAsync("/api/products", NewProduct() with { StoreId = HeadStoreId });

        Assert.Equal(HttpStatusCode.BadRequest, withoutStore.StatusCode);
        Assert.Equal(HttpStatusCode.Created, withStore.StatusCode);
        var created = await withStore.Content.ReadFromJsonAsync<ProductDto>();
        Assert.Equal(HeadStoreId, created!.StoreId);
        Assert.Equal("Headquarters", created.Source);
        Assert.True(created.IsActive);
        var line = Assert.Single(created.Recipe);
        Assert.Equal(Cabbage, line.IngredientId);
        Assert.Equal("高麗菜", line.IngredientName);
        Assert.Equal(10m, line.Quantity);
    }

    [Fact]
    public async Task 店長新增商品_成為店限定商品_且偽造storeId無效()
    {
        var manager1 = await api.CreateClientAsAsync("manager1");

        // 總店店長在請求中指定左營店，後端應忽略並使用 Token 中的門市
        var response = await manager1.PostAsJsonAsync("/api/products", NewProduct() with { StoreId = 2 });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<ProductDto>();
        Assert.Equal(HeadStoreId, created!.StoreId);
        Assert.Equal("StoreExclusive", created.Source);
    }

    [Fact]
    public async Task 員工新增商品或調整售價_回傳403()
    {
        var staff = await api.CreateClientAsAsync("staff1");

        var create = await staff.PostAsJsonAsync("/api/products", NewProduct());
        var settings = await staff.PatchAsJsonAsync("/api/products/1/store-settings", new { price = 1m });

        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, settings.StatusCode);
    }

    // ==================== 總部商品：店長的權限邊界 ====================

    [Fact]
    public async Task 店長修改總部商品的名稱或配方_回傳403_且資料不變()
    {
        var hq = await CreateHeadquartersProductAsync();
        var manager1 = await api.CreateClientAsAsync("manager1");

        var response = await manager1.PutAsJsonAsync($"/api/products/{hq.Id}",
            new ProductBody("店長偷改的名稱", 999, [new(Pork, 500)], RowVersion: hq.RowVersion));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var after = await manager1.GetFromJsonAsync<ProductDto>($"/api/products/{hq.Id}");
        Assert.Equal(hq.Name, after!.Name);
        Assert.Equal(Cabbage, Assert.Single(after.Recipe).IngredientId);
    }

    [Fact]
    public async Task 店長調整總部商品的門市售價與上下架_成功()
    {
        var hq = await CreateHeadquartersProductAsync();
        var manager1 = await api.CreateClientAsAsync("manager1");

        var response = await manager1.PatchAsJsonAsync($"/api/products/{hq.Id}/store-settings",
            new { price = 150m, isActive = false });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<ProductDto>();
        Assert.Equal(150m, updated!.Price);
        Assert.False(updated.IsActive);
        Assert.Equal(hq.Name, updated.Name);   // 名稱、配方不受影響
    }

    [Fact]
    public async Task 店長刪除總部商品_回傳403()
    {
        var hq = await CreateHeadquartersProductAsync();
        var manager1 = await api.CreateClientAsAsync("manager1");

        var response = await manager1.DeleteAsync($"/api/products/{hq.Id}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // ==================== 店限定商品 ====================

    [Fact]
    public async Task 店長可以修改自己的店限定商品_含名稱與配方_售價不受PUT影響()
    {
        var manager1 = await api.CreateClientAsAsync("manager1");
        var created = await CreateAsync(manager1, NewProduct());   // 售價 100
        var newName = UniqueName();

        // 即使請求裡帶了 price，PUT 也只修改名稱與配方；售價一律透過 store-settings 調整
        var response = await manager1.PutAsJsonAsync($"/api/products/{created.Id}",
            new ProductBody(newName, 80, [new(Pork, 20)], RowVersion: created.RowVersion));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<ProductDto>();
        Assert.Equal(newName, updated!.Name);
        Assert.Equal(100m, updated.Price);
        var line = Assert.Single(updated.Recipe);   // 舊配方（高麗菜）整份被取代
        Assert.Equal(Pork, line.IngredientId);
        Assert.Equal(20m, line.Quantity);
    }

    [Fact]
    public async Task 老闆修改總部商品的配方_不會覆寫店長調整過的門市售價()
    {
        var hq = await CreateHeadquartersProductAsync();   // 售價 100
        var manager1 = await api.CreateClientAsAsync("manager1");
        var boss = await api.CreateClientAsAsync("boss");
        var patched = await (await manager1.PatchAsJsonAsync($"/api/products/{hq.Id}/store-settings", new { price = 99m }))
            .Content.ReadFromJsonAsync<ProductDto>();

        // 老闆調整配方時，請求裡的 price 不應蓋掉門市自己的售價
        // （調價後版本號已改變，老闆要用最新的版本號送出）
        var response = await boss.PutAsJsonAsync($"/api/products/{hq.Id}",
            new ProductBody(hq.Name, 110, [new(Cabbage, 12)], RowVersion: patched!.RowVersion));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<ProductDto>();
        Assert.Equal(99m, updated!.Price);
        Assert.Equal(12m, Assert.Single(updated.Recipe).Quantity);
    }

    [Fact]
    public async Task 兩人修改同一商品_用舊版本號送出的回傳409_沒帶版本號回傳400()
    {
        var manager1 = await api.CreateClientAsAsync("manager1");
        var original = await CreateAsync(manager1, NewProduct());   // 兩人都看到這個版本

        // 第一個人先改成功
        var first = await manager1.PutAsJsonAsync($"/api/products/{original.Id}",
            new ProductBody(original.Name, 0, [new(Cabbage, 20)], RowVersion: original.RowVersion));
        // 第二個人拿著舊畫面送出：若沒有樂觀鎖，會把第一個人的修改整份蓋掉
        var stale = await manager1.PutAsJsonAsync($"/api/products/{original.Id}",
            new ProductBody(original.Name, 0, [new(Pork, 30)], RowVersion: original.RowVersion));
        var missing = await manager1.PutAsJsonAsync($"/api/products/{original.Id}",
            new ProductBody(original.Name, 0, [new(Pork, 30)]));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        var current = await manager1.GetFromJsonAsync<ProductDto>($"/api/products/{original.Id}");
        Assert.Equal(Cabbage, Assert.Single(current!.Recipe).IngredientId);   // 第一個人的修改仍在
    }

    // ==================== 上下架與出餐 ====================

    [Fact]
    public async Task 下架的商品無法出餐且不扣庫存_重新上架後恢復()
    {
        await ResetHeadStoreStockAsync();
        var manager1 = await api.CreateClientAsAsync("manager1");
        var product = await CreateAsync(manager1, NewProduct());

        await manager1.PatchAsJsonAsync($"/api/products/{product.Id}/store-settings", new { isActive = false });
        var stockBefore = await GetStockAsync(Cabbage);
        var whileInactive = await manager1.PostAsJsonAsync($"/api/products/{product.Id}/serve", new { quantity = 1 });

        Assert.Equal(HttpStatusCode.NotFound, whileInactive.StatusCode);
        Assert.Equal(stockBefore, await GetStockAsync(Cabbage));

        await manager1.PatchAsJsonAsync($"/api/products/{product.Id}/store-settings", new { isActive = true });
        var afterReactivate = await manager1.PostAsJsonAsync($"/api/products/{product.Id}/serve", new { quantity = 1 });

        Assert.Equal(HttpStatusCode.OK, afterReactivate.StatusCode);
    }

    [Fact]
    public async Task 調整門市設定時沒有提供任何欄位_回傳400()
    {
        var manager1 = await api.CreateClientAsAsync("manager1");
        var product = await CreateAsync(manager1, NewProduct());

        var response = await manager1.PatchAsJsonAsync($"/api/products/{product.Id}/store-settings", new { });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ==================== 配方驗證 ====================

    [Fact]
    public async Task 配方使用他店食材_回傳400()
    {
        var manager1 = await api.CreateClientAsAsync("manager1");

        var response = await manager1.PostAsJsonAsync("/api/products",
            NewProduct() with { Recipe = [new(OtherStoreEgg, 1)] });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task 配方為空_含null項目_或同一食材重複_回傳400()
    {
        var manager1 = await api.CreateClientAsAsync("manager1");

        var empty = await manager1.PostAsJsonAsync("/api/products", NewProduct() with { Recipe = [] });
        // [MinLength(1)] 會把 null 算成一項，必須另外擋下，否則後續處理會丟出 NullReferenceException（500）
        var nullItem = await manager1.PostAsJsonAsync("/api/products",
            new { name = UniqueName(), price = 10m, recipe = new object?[] { null } });
        var duplicated = await manager1.PostAsJsonAsync("/api/products",
            NewProduct() with { Recipe = [new(Cabbage, 10), new(Cabbage, 20)] });

        var nullRecipe = await manager1.PostAsJsonAsync("/api/products",
            new { name = UniqueName(), price = 10m, recipe = (object[]?)null });   // 配方本身為 null（不能變成 500）

        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, nullItem.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, nullRecipe.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, duplicated.StatusCode);
    }

    [Fact]
    public async Task 同門市商品名稱重複_回傳409()
    {
        var manager1 = await api.CreateClientAsAsync("manager1");
        var first = await CreateAsync(manager1, NewProduct());

        var response = await manager1.PostAsJsonAsync("/api/products", NewProduct() with { Name = first.Name });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    // ==================== 刪除 ====================

    [Fact]
    public async Task 已有出餐紀錄的商品不能刪除_回傳409()
    {
        await ResetHeadStoreStockAsync();
        var manager1 = await api.CreateClientAsAsync("manager1");
        var product = await CreateAsync(manager1, NewProduct());
        var serve = await manager1.PostAsJsonAsync($"/api/products/{product.Id}/serve", new { quantity = 1 });
        Assert.Equal(HttpStatusCode.OK, serve.StatusCode);

        var response = await manager1.DeleteAsync($"/api/products/{product.Id}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var stillThere = await manager1.GetAsync($"/api/products/{product.Id}");
        Assert.Equal(HttpStatusCode.OK, stillThere.StatusCode);
    }

    [Fact]
    public async Task 沒有出餐紀錄的店限定商品_店長可以刪除()
    {
        var manager1 = await api.CreateClientAsAsync("manager1");
        var product = await CreateAsync(manager1, NewProduct());

        var response = await manager1.DeleteAsync($"/api/products/{product.Id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var gone = await manager1.GetAsync($"/api/products/{product.Id}");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    // ==================== 門市隔離 ====================

    [Fact]
    public async Task 店長只看得到自己門市的商品_存取他店商品一律回傳404()
    {
        var manager1 = await api.CreateClientAsAsync("manager1");

        var list = await manager1.GetFromJsonAsync<List<ProductDto>>("/api/products");
        var get = await manager1.GetAsync($"/api/products/{OtherStoreProductId}");
        var patch = await manager1.PatchAsJsonAsync($"/api/products/{OtherStoreProductId}/store-settings",
            new { isActive = false });

        Assert.NotEmpty(list!);
        Assert.All(list!, p => Assert.Equal(HeadStoreId, p.StoreId));
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, patch.StatusCode);
    }

    // ==================== 食材單價（之後計算叫貨金額用） ====================

    [Fact]
    public async Task 老闆新增食材時會儲存單價_單價為負數回傳400()
    {
        var boss = await api.CreateClientAsAsync("boss");
        var name = UniqueName();

        var negative = await boss.PostAsJsonAsync("/api/ingredients",
            new { name = UniqueName(), unit = "g", stock = 100m, safetyStock = 10m, minOrderQty = 50m, unitCost = -1m, storeId = HeadStoreId });
        var valid = await boss.PostAsJsonAsync("/api/ingredients",
            new { name, unit = "g", stock = 100m, safetyStock = 10m, minOrderQty = 50m, unitCost = 0.035m, storeId = HeadStoreId });

        Assert.Equal(HttpStatusCode.BadRequest, negative.StatusCode);
        Assert.Equal(HttpStatusCode.Created, valid.StatusCode);
        var created = await valid.Content.ReadFromJsonAsync<IngredientDto>();
        Assert.Equal(0.035m, created!.UnitCost);   // 單價精確到小數 4 位（例如每公克 0.035 元）
    }

    [Fact]
    public async Task 單價只能由老闆設定_店長新增或修改單價回傳403_回送相同單價則允許()
    {
        var boss = await api.CreateClientAsAsync("boss");
        var manager1 = await api.CreateClientAsAsync("manager1");
        var name = UniqueName();

        // 店長新增食材時自訂單價：單價是叫貨金額與核准上限的計算依據，下單的人不能自己決定
        var managerCreate = await manager1.PostAsJsonAsync("/api/ingredients",
            new { name = UniqueName(), unit = "g", stock = 1m, safetyStock = 0m, minOrderQty = 0m, unitCost = 0.5m });
        Assert.Equal(HttpStatusCode.Forbidden, managerCreate.StatusCode);

        var created = await (await boss.PostAsJsonAsync("/api/ingredients",
                new { name, unit = "g", stock = 100m, safetyStock = 10m, minOrderQty = 50m, unitCost = 0.5m, storeId = HeadStoreId }))
            .Content.ReadFromJsonAsync<IngredientDto>();

        // 店長把單價改低（例如想讓叫貨金額低於核准上限）→ 403，單價不變
        var lowered = await manager1.PutAsJsonAsync($"/api/ingredients/{created!.Id}",
            new { name, unit = "g", stock = 100m, safetyStock = 10m, minOrderQty = 50m, unitCost = 0.0001m, rowVersion = created.RowVersion });
        Assert.Equal(HttpStatusCode.Forbidden, lowered.StatusCode);

        // 前端常把查到的整筆資料改完再送回來：單價沒有變動就允許，店長仍可修改庫存等其他欄位
        var unchanged = await manager1.PutAsJsonAsync($"/api/ingredients/{created.Id}",
            new { name, unit = "g", stock = 80m, safetyStock = 10m, minOrderQty = 50m, unitCost = 0.5m, rowVersion = created.RowVersion });
        Assert.Equal(HttpStatusCode.OK, unchanged.StatusCode);
        var afterManager = await unchanged.Content.ReadFromJsonAsync<IngredientDto>();

        var bossUpdate = await boss.PutAsJsonAsync($"/api/ingredients/{created.Id}",
            new { name, unit = "g", stock = 80m, safetyStock = 10m, minOrderQty = 50m, unitCost = 0.6m, rowVersion = afterManager!.RowVersion });
        Assert.Equal(HttpStatusCode.OK, bossUpdate.StatusCode);
        Assert.Equal(0.6m, (await bossUpdate.Content.ReadFromJsonAsync<IngredientDto>())!.UnitCost);
    }

    [Fact]
    public async Task 食材建立後不能修改單位_老闆也一樣_回傳422()
    {
        var boss = await api.CreateClientAsAsync("boss");
        var name = UniqueName();
        var created = await (await boss.PostAsJsonAsync("/api/ingredients",
                new { name, unit = "g", stock = 100m, safetyStock = 10m, minOrderQty = 50m, unitCost = 0.05m, storeId = HeadStoreId }))
            .Content.ReadFromJsonAsync<IngredientDto>();

        // g 改成 kg：庫存數字、配方用量、單價的意義會全部悄悄改變，所以不允許
        var changed = await boss.PutAsJsonAsync($"/api/ingredients/{created!.Id}",
            new { name, unit = "kg", stock = 100m, safetyStock = 10m, minOrderQty = 50m, rowVersion = created.RowVersion });
        var same = await boss.PutAsJsonAsync($"/api/ingredients/{created.Id}",
            new { name, unit = "g", stock = 90m, safetyStock = 10m, minOrderQty = 50m, rowVersion = created.RowVersion });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, changed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);   // 單位不變時，其他欄位照常可以修改
    }

    [Fact]
    public async Task 食材改名為同門市已存在的名稱_回傳409()
    {
        var manager1 = await api.CreateClientAsAsync("manager1");
        var first = UniqueName();
        var second = UniqueName();
        await manager1.PostAsJsonAsync("/api/ingredients",
            new { name = first, unit = "g", stock = 1m, safetyStock = 0m, minOrderQty = 0m });
        var created = await (await manager1.PostAsJsonAsync("/api/ingredients",
                new { name = second, unit = "g", stock = 1m, safetyStock = 0m, minOrderQty = 0m }))
            .Content.ReadFromJsonAsync<IngredientDto>();

        var response = await manager1.PutAsJsonAsync($"/api/ingredients/{created!.Id}",
            new { name = first, unit = "g", stock = 1m, safetyStock = 0m, minOrderQty = 0m, rowVersion = created.RowVersion });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task 員工看不到食材單價_店長看得到()
    {
        var staff = await api.CreateClientAsAsync("staff1");
        var manager1 = await api.CreateClientAsAsync("manager1");

        var staffView = await staff.GetFromJsonAsync<List<IngredientDto>>("/api/ingredients");
        var staffSingle = await staff.GetFromJsonAsync<IngredientDto>($"/api/ingredients/{Cabbage}");
        var managerView = await manager1.GetFromJsonAsync<List<IngredientDto>>("/api/ingredients");

        // 單價屬於財務資訊（設計文件第 2 節：員工只看營運資訊）
        Assert.All(staffView!, i => Assert.Null(i.UnitCost));
        Assert.Null(staffSingle!.UnitCost);
        Assert.Equal(0.05m, managerView!.Single(i => i.Id == Cabbage).UnitCost);
    }

    [Fact]
    public async Task 修改食材時沒有提供單價_保留原本的單價()
    {
        var boss = await api.CreateClientAsAsync("boss");
        var manager1 = await api.CreateClientAsAsync("manager1");
        var name = UniqueName();
        var created = await (await boss.PostAsJsonAsync("/api/ingredients",
                new { name, unit = "g", stock = 100m, safetyStock = 10m, minOrderQty = 50m, unitCost = 0.5m, storeId = HeadStoreId }))
            .Content.ReadFromJsonAsync<IngredientDto>();

        // 模擬加入單價欄位之前就寫好的前端：PUT 不帶 unitCost
        var response = await manager1.PutAsJsonAsync($"/api/ingredients/{created!.Id}",
            new { name, unit = "g", stock = 200m, safetyStock = 10m, minOrderQty = 50m, rowVersion = created.RowVersion });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<IngredientDto>();
        Assert.Equal(0.5m, updated!.UnitCost);   // 沒有被歸零
    }

    [Fact]
    public async Task 數值超過資料庫可儲存的小數位數_回傳400而不是自動四捨五入()
    {
        var manager1 = await api.CreateClientAsAsync("manager1");

        // 配方用量、售價存成小數 2 位，單價存成小數 4 位；超過時應明確拒絕，不能悄悄改掉使用者輸入的數字
        var recipeQuantity = await manager1.PostAsJsonAsync("/api/products",
            NewProduct() with { Recipe = [new(Cabbage, 0.015m)] });
        var price = await manager1.PostAsJsonAsync("/api/products", NewProduct() with { Price = 1.005m });
        var unitCost = await manager1.PostAsJsonAsync("/api/ingredients",
            new { name = UniqueName(), unit = "g", stock = 1m, safetyStock = 0m, minOrderQty = 0m, unitCost = 0.00001m });
        // 庫存相關欄位也是小數 2 位
        var stock = await manager1.PostAsJsonAsync("/api/ingredients",
            new { name = UniqueName(), unit = "g", stock = 1234.567m, safetyStock = 0m, minOrderQty = 0m });

        Assert.Equal(HttpStatusCode.BadRequest, recipeQuantity.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, price.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unitCost.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, stock.StatusCode);
    }

    // ---------- 測試輔助 ----------

    private record RecipeLine(int IngredientId, decimal Quantity);
    private record ProductBody(string Name, decimal Price, List<RecipeLine> Recipe, int? StoreId = null,
        string? RowVersion = null);   // 修改（PUT）時必填；JSON 中是 Base64 字串
    private record RecipeDto(int IngredientId, string IngredientName, string Unit, decimal Quantity);
    private record ProductDto(int Id, int StoreId, string Name, decimal Price, string Source, bool IsActive,
        List<RecipeDto> Recipe, string RowVersion);
    // unitCost 對員工為 null；rowVersion 在 JSON 中是 Base64 字串
    private record IngredientDto(int Id, decimal? UnitCost, string? RowVersion);

    /// <summary>名稱加上亂數，避免和其他測試（或重複執行）建立的商品撞名</summary>
    private static string UniqueName() => $"測試商品-{Guid.NewGuid():N}"[..20];

    /// <summary>預設商品：用 10g 高麗菜，總店的食材</summary>
    private static ProductBody NewProduct() => new(UniqueName(), 100, [new(Cabbage, 10)]);

    private static async Task<ProductDto> CreateAsync(HttpClient client, ProductBody body)
    {
        var response = await client.PostAsJsonAsync("/api/products", body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProductDto>())!;
    }

    /// <summary>由老闆替總店建立一個總部商品</summary>
    private async Task<ProductDto> CreateHeadquartersProductAsync()
    {
        var boss = await api.CreateClientAsAsync("boss");
        return await CreateAsync(boss, NewProduct() with { StoreId = HeadStoreId });
    }

    /// <summary>總店食材庫存設為充足，避免其他測試把庫存扣光導致出餐變成 422</summary>
    private async Task ResetHeadStoreStockAsync()
    {
        await using var ctx = db.CreateContext();
        await ctx.Ingredients.Where(i => i.Id <= 3).ExecuteUpdateAsync(s => s.SetProperty(i => i.Stock, 99999m));
    }

    private async Task<decimal> GetStockAsync(int ingredientId)
    {
        await using var ctx = db.CreateContext();
        return await ctx.Ingredients.Where(i => i.Id == ingredientId).Select(i => i.Stock).SingleAsync();
    }
}
