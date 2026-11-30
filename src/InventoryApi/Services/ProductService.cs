using InventoryApi.Data;
using InventoryApi.Dtos;
using InventoryApi.Models;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Services;

/// <summary>商品操作的結果狀態；Controller 依此轉換成 HTTP 狀態碼</summary>
public enum ProductStatus
{
    Success,
    NotFound,    // 404：不存在，或屬於其他門市（不透露他店有哪些商品）
    Forbidden,   // 403：看得到，但沒有權限做這個操作（例如店長修改總部商品的配方）
    Invalid,     // 400：輸入不符規則（例如配方用了他店食材）
    Conflict,    // 409：與現有資料衝突（名稱重複、已有出餐紀錄不能刪除）
}

/// <summary>商品操作結果：成功時附上商品，失敗時附上給使用者看的原因</summary>
public record ProductResult(ProductStatus Status, Product? Product = null, string? Error = null)
{
    public static ProductResult Ok(Product product) => new(ProductStatus.Success, product);
    public static ProductResult Fail(ProductStatus status, string? error = null) => new(status, null, error);
}

/// <summary>
/// 商品與配方管理的業務邏輯（PR 2-1）。
/// </summary>
/// <remarks>
/// 所有方法都有 storeScope 參數，意義與 InventoryService.ServeAsync 相同：
/// null＝老闆（不限門市），數字＝店長或員工，只能存取該門市。
/// 由 Controller 從 Token 取得後傳入，Service 不讀取 HTTP 請求，因此可以單獨測試。
/// </remarks>
public class ProductService(AppDbContext db)
{
    /// <summary>列出可見的商品（含配方）</summary>
    public Task<List<Product>> GetAllAsync(int? storeScope) =>
        WithRecipe(Visible(storeScope)).AsNoTracking().OrderBy(p => p.Id).ToListAsync();

    /// <summary>查詢單一商品；不存在或屬於他店時回傳 null</summary>
    public Task<Product?> GetAsync(int id, int? storeScope) =>
        WithRecipe(Visible(storeScope)).AsNoTracking().FirstOrDefaultAsync(p => p.Id == id);

    /// <summary>
    /// 新增商品。商品來源由「誰建立」決定，不接受前端指定：
    /// 老闆建立的是總部商品（必須指定門市），店長建立的是自己門市的店限定商品。
    /// </summary>
    public async Task<ProductResult> CreateAsync(ProductRequest req, int? storeScope)
    {
        // 店長：一律使用 Token 的門市，忽略請求中的 storeId（防止偽造），與食材 API 相同
        var storeId = storeScope ?? req.StoreId;
        if (storeId is null)
            return ProductResult.Fail(ProductStatus.Invalid, "老闆新增商品時必須指定 storeId");
        if (!await db.Stores.AnyAsync(s => s.Id == storeId))
            return ProductResult.Fail(ProductStatus.Invalid, "指定的門市不存在");

        var product = new Product
        {
            StoreId = storeId.Value,
            Source = storeScope is null ? ProductSource.Headquarters : ProductSource.StoreExclusive,
            Price = req.Price,   // 售價只在建立時設定；之後一律透過 store-settings 調整
        };
        db.Products.Add(product);
        return await ApplyDefinitionAsync(product, req);
    }

    /// <summary>
    /// 修改商品的名稱與配方（配方整份取代）。不修改售價：
    /// 總部商品的售價屬於門市，老闆調整配方時若一併寫入售價，會蓋掉店長設定的門市價格
    /// </summary>
    public async Task<ProductResult> UpdateAsync(int id, ProductUpdateRequest req, int? storeScope)
    {
        var product = await WithRecipe(Visible(storeScope)).FirstOrDefaultAsync(p => p.Id == id);
        if (product is null)
            return ProductResult.Fail(ProductStatus.NotFound);
        if (!CanChangeDefinition(product, storeScope))
            return ProductResult.Fail(ProductStatus.Forbidden, "總部商品的名稱與配方只能由總部修改；門市可以調整售價與上下架");

        // 樂觀鎖第一道檢查：送來的版本與資料庫目前的版本不同 → 期間已被別人修改
        if (!product.RowVersion.SequenceEqual(req.RowVersion!))
            return ProductResult.Fail(ProductStatus.Conflict, ConcurrentEditMessage);

        // 第二道檢查：以「前端當時看到的版本」作為比對值，寫入時產生 UPDATE … WHERE RowVersion = @原始值，
        // 擋下「讀取之後、寫入之前」剛好被別人修改的情況（與 IngredientsController.Update 相同做法）
        var entry = db.Entry(product);
        entry.Property(p => p.RowVersion).OriginalValue = req.RowVersion!;
        // 只改配方、名稱沒變時，商品列本身沒有變更，EF Core 不會送出 UPDATE，版本號也不會前進，
        // 別人拿舊版本號仍能通過檢查。因此強制更新商品列：配方屬於商品的一部分，改配方就是改商品
        entry.Property(p => p.Name).IsModified = true;

        return await ApplyDefinitionAsync(product, req);
    }

    /// <summary>調整門市設定（售價、上下架）：店長對總部商品也能做，只更新有提供的欄位</summary>
    public async Task<ProductResult> UpdateStoreSettingsAsync(int id, ProductStoreSettingsRequest req, int? storeScope)
    {
        var product = await Visible(storeScope).FirstOrDefaultAsync(p => p.Id == id);
        if (product is null)
            return ProductResult.Fail(ProductStatus.NotFound);

        if (req.Price is decimal price) product.Price = price;
        if (req.IsActive is bool isActive) product.IsActive = isActive;
        if (await TrySaveAsync(id) is { } failure)
            return failure;

        return await ReloadAsync(id);
    }

    /// <summary>
    /// 刪除商品。已有出餐紀錄的商品不能刪除（只能下架），否則出餐報表會出現「找不到的商品」。
    /// </summary>
    public async Task<ProductResult> DeleteAsync(int id, int? storeScope)
    {
        var product = await Visible(storeScope).FirstOrDefaultAsync(p => p.Id == id);
        if (product is null)
            return ProductResult.Fail(ProductStatus.NotFound);
        if (!CanChangeDefinition(product, storeScope))
            return ProductResult.Fail(ProductStatus.Forbidden, "總部商品只能由總部刪除；門市可以改為下架");

        // 第一道防線：先檢查，回傳清楚的原因；第二道防線是 ServeRecords 外鍵（見 TrySaveAsync）
        if (await db.ServeRecords.AnyAsync(r => r.ProductId == id))
            return ProductResult.Fail(ProductStatus.Conflict, HasServeRecordsMessage);

        db.Products.Remove(product);   // 配方項目由資料庫的 CASCADE 一併刪除
        if (await TrySaveAsync(id) is { } failure)
            return failure;

        return ProductResult.Ok(product);
    }

    // ---------- 內部方法 ----------

    /// <summary>
    /// 權限邊界集中在這裡：能不能改商品的「定義」（名稱、配方）或刪除。
    /// 老闆可以改所有商品；店長只能改店限定商品。
    /// 店長存取他店商品的情況在 Visible() 就已經被過濾成 NotFound，不會走到這裡。
    /// </summary>
    private static bool CanChangeDefinition(Product product, int? storeScope) =>
        storeScope is null || product.Source == ProductSource.StoreExclusive;

    /// <summary>新增與修改共用：驗證後寫入名稱與配方</summary>
    private async Task<ProductResult> ApplyDefinitionAsync(Product product, ProductDefinitionRequest req)
    {
        var name = req.Name.Trim();

        // 先檢查名稱重複，回傳清楚的 409；資料庫的唯一索引是第二道防線（見 TrySaveAsync）
        if (await db.Products.AnyAsync(p => p.StoreId == product.StoreId && p.Name == name && p.Id != product.Id))
            return ProductResult.Fail(ProductStatus.Conflict, DuplicateNameMessage);

        var recipeError = await ValidateRecipeAsync(req.Recipe, product.StoreId);
        if (recipeError is not null)
            return ProductResult.Fail(ProductStatus.Invalid, recipeError);

        product.Name = name;
        SyncRecipe(product, req.Recipe);
        if (await TrySaveAsync(product.Id) is { } failure)
            return failure;

        return await ReloadAsync(product.Id);
    }

    /// <summary>
    /// 寫入成功後重新查詢一次，載入配方中的食材名稱與單位，給 API 回應使用。
    /// 寫入與重新查詢之間若剛好被別人刪除，回傳 NotFound，而不是對 null 取值造成 500
    /// </summary>
    private async Task<ProductResult> ReloadAsync(int productId) =>
        await GetAsync(productId, storeScope: null) is { } product
            ? ProductResult.Ok(product)
            : ProductResult.Fail(ProductStatus.NotFound);

    private const string DuplicateNameMessage = "同一家門市已有相同名稱的商品";
    private const string InvalidIngredientMessage = "配方中有食材不存在或不屬於此門市";
    private const string HasServeRecordsMessage = "此商品已有出餐紀錄，無法刪除；請改為下架";
    private const string ConcurrentEditMessage = "商品剛被其他人修改，請重新整理後再試";

    /// <summary>
    /// 寫入資料庫；成功回傳 null，失敗回傳對應的業務結果。
    /// </summary>
    /// <remarks>
    /// 所有寫入都是「先檢查、再寫入」，兩者之間若剛好有別人改了資料，會由資料庫約束擋下（第二道防線）。
    /// 這裡把這些「預期中的競態」轉成清楚的 4xx，而不是 500。
    /// 只攔截下列情況，其他錯誤（逾時、死結、程式錯誤）照常往外拋並留下紀錄，不會被誤報成錯誤的原因。
    /// 每一種情況都有對應的測試（tests/InventoryApi.Tests/RaceConditionTests.cs）。
    /// </remarks>
    private async Task<ProductResult?> TrySaveAsync(int productId)
    {
        try
        {
            await db.SaveChangesAsync();
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            // 預期更新或刪除 1 筆，實際影響 0 筆：讀取之後，資料被別人修改（RowVersion 不符）或刪除了。
            // 新增時（Id 尚未產生）不會是「找不到」→ 409；
            // 商品本身被刪除 → 404；商品還在（被別人修改）→ 409，請使用者重新整理
            db.ChangeTracker.Clear();
            if (productId == 0)
                return ProductResult.Fail(ProductStatus.Conflict, ConcurrentEditMessage);
            return await db.Products.AnyAsync(p => p.Id == productId)
                ? ProductResult.Fail(ProductStatus.Conflict, ConcurrentEditMessage)
                : ProductResult.Fail(ProductStatus.NotFound);
        }
        catch (DbUpdateException ex) when (ex.IsViolationOf(AppDbContext.UxProductStoreName))
        {
            // 名稱檢查通過後，剛好有人建立了同名商品
            return ProductResult.Fail(ProductStatus.Conflict, DuplicateNameMessage);
        }
        catch (DbUpdateException ex) when (ex.IsViolationOf(AppDbContext.FkRecipeItemProduct))
        {
            // 修改配方時，商品剛好被刪除（只新增配方項目時，寫入的只有 INSERT，會撞上這個外鍵）
            return ProductResult.Fail(ProductStatus.NotFound);
        }
        catch (DbUpdateException ex) when (ex.IsViolationOf(AppDbContext.FkRecipeItemIngredient))
        {
            // 配方檢查通過後，配方要用的食材剛好被刪除
            return ProductResult.Fail(ProductStatus.Invalid, InvalidIngredientMessage);
        }
        catch (DbUpdateException ex) when (ex.IsViolationOf(AppDbContext.UxRecipeItemProductIngredient))
        {
            // 兩人同時修改同一個商品的配方，並加入了同一種食材
            return ProductResult.Fail(ProductStatus.Conflict, ConcurrentEditMessage);
        }
        catch (DbUpdateException ex) when (ex.IsViolationOf(AppDbContext.FkServeRecordProduct))
        {
            // 刪除前的「沒有出餐紀錄」檢查通過後，剛好有人出餐
            return ProductResult.Fail(ProductStatus.Conflict, HasServeRecordsMessage);
        }
    }

    /// <summary>配方規則：至少一項、沒有空白項目、同一食材不重複、食材必須存在且屬於同一家門市</summary>
    private async Task<string?> ValidateRecipeAsync(List<RecipeItemRequest> recipe, int storeId)
    {
        if (recipe.Count == 0)
            return "配方至少需要一項食材";

        // JSON 中的 null 項目：[MinLength(1)] 會把它算成一項，模型驗證也不會檢查集合裡的 null
        if (recipe.Any(r => r is null))
            return "配方中有空白的項目";

        var ingredientIds = recipe.Select(r => r.IngredientId).ToList();
        if (ingredientIds.Distinct().Count() != ingredientIds.Count)
            return "配方中同一食材只能出現一次";

        // 他店食材與不存在的食材回傳同一個訊息，不透露其他門市有哪些食材
        var found = await db.Ingredients.CountAsync(i => ingredientIds.Contains(i.Id) && i.StoreId == storeId);
        return found == ingredientIds.Count ? null : InvalidIngredientMessage;
    }

    /// <summary>
    /// 把配方同步成請求的內容：保留的食材只更新用量，移除的刪除，新的加入。
    /// 不用「全部刪除再全部新增」：同一食材的刪除與新增在同一次 SaveChanges 裡，
    /// 可能撞上 (ProductId, IngredientId) 唯一索引；只更新差異也讓資料變動最少。
    /// </summary>
    private static void SyncRecipe(Product product, List<RecipeItemRequest> recipe)
    {
        var wanted = recipe.ToDictionary(r => r.IngredientId, r => r.Quantity);

        product.Recipe.RemoveAll(r => !wanted.ContainsKey(r.IngredientId));   // 從集合移除 → EF Core 刪除該列
        foreach (var item in product.Recipe)
            item.Quantity = wanted[item.IngredientId];

        var existing = product.Recipe.Select(r => r.IngredientId).ToHashSet();
        product.Recipe.AddRange(wanted
            .Where(w => !existing.Contains(w.Key))
            .Select(w => new RecipeItem { IngredientId = w.Key, Quantity = w.Value }));
    }

    /// <summary>目前使用者「看得到」的商品：老闆看全部，其他人只看自己門市（門市過濾集中在一處）</summary>
    private IQueryable<Product> Visible(int? storeScope) =>
        storeScope is null ? db.Products : db.Products.Where(p => p.StoreId == storeScope);

    private static IQueryable<Product> WithRecipe(IQueryable<Product> query) =>
        query.Include(p => p.Recipe).ThenInclude(r => r.Ingredient);
}
