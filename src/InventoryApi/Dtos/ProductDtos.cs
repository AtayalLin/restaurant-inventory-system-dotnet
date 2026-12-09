using System.ComponentModel.DataAnnotations;
using InventoryApi.Models;

namespace InventoryApi.Dtos;

/// <summary>
/// 修改商品定義（PUT /api/products/{id}）：名稱與整份配方。
/// </summary>
/// <remarks>
/// 刻意不含售價：總部商品的售價屬於門市，若老闆調整配方時一併送出售價，會蓋掉店長設定的門市價格。
/// 售價一律透過 PATCH /api/products/{id}/store-settings 調整（老闆、店長都可以）。
/// 請求中若多帶了 price，會被忽略。
/// </remarks>
public class ProductDefinitionRequest
{
    [Required(ErrorMessage = "請輸入商品名稱"), MaxLength(100)]
    public string Name { get; set; } = "";

    // 配方是「整份取代」：送來的就是修改後的完整配方，沒列出的食材會從配方移除
    [MinLength(1, ErrorMessage = "配方至少需要一項食材")]
    public List<RecipeItemRequest> Recipe { get; set; } = [];
}

/// <summary>修改商品（PUT /api/products/{id}）：商品定義＋讀取時的版本號</summary>
public class ProductUpdateRequest : ProductDefinitionRequest
{
    // 樂觀鎖：GET 時拿到的 rowVersion，原封不動送回來。
    // 版本不符（期間已被別人修改）回 409，避免後送出的人把別人的修改整份蓋掉
    [Required(ErrorMessage = "修改時必須提供 rowVersion")]
    public byte[]? RowVersion { get; set; }
}

/// <summary>新增商品（POST /api/products）：商品定義＋初始售價＋門市</summary>
public class ProductRequest : ProductDefinitionRequest
{
    [Range(typeof(decimal), "0", "999999", ErrorMessage = "售價不可為負數")]
    [DecimalPlaces(2)]                        // 對應資料庫 decimal(10,2)
    public decimal Price { get; set; }

    // 只有老闆新增商品時使用（指定門市）；店長送來的值會被忽略，一律以 Token 的門市為準
    public int? StoreId { get; set; }
}

/// <summary>配方中的一項：用哪個食材、每份用多少</summary>
public class RecipeItemRequest
{
    public int IngredientId { get; set; }

    [Range(typeof(decimal), "0.01", "999999", ErrorMessage = "每份用量必須大於 0")]
    [DecimalPlaces(2)]                        // 對應資料庫 decimal(10,2)
    public decimal Quantity { get; set; }
}

/// <summary>
/// 門市設定（PATCH /api/products/{id}/store-settings）：店長可以調整的欄位。
/// 只更新有提供的欄位，所以都設為可為 null；兩個都沒提供時回 400。
/// </summary>
/// <remarks>
/// 不要求 rowVersion：PATCH 只改指定的欄位，不會蓋掉別人改的其他欄位（例如老闆剛改的配方），
/// 前端不必先取得最新版本號就能調價或上下架。
///
/// 但要注意兩件事（SQL Server 的 rowversion 只要該列有任何更新就會改變，無法略過）：
/// 1. 調價或上下架後商品的版本號會前進：別人正在編輯、還沒送出的 PUT 會得到 409，重新整理後再送即可
/// 2. 讀取與寫入之間若剛好有人修改同一個商品，這次 PATCH 也會得到 409（間隔只有幾毫秒，極少發生）
/// </remarks>
public class ProductStoreSettingsRequest : IValidatableObject
{
    [Range(typeof(decimal), "0", "999999", ErrorMessage = "售價不可為負數")]
    [DecimalPlaces(2)]
    public decimal? Price { get; set; }

    public bool? IsActive { get; set; }

    // [ApiController] 會自動執行這個驗證，失敗時回傳 400 ValidationProblem
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Price is null && IsActive is null)
            yield return new ValidationResult("請至少提供 price 或 isActive 其中一項");
    }
}

/// <summary>
/// 商品的 API 回應。不直接回傳 Entity：
/// 避免把 RecipeItem → Ingredient 整串（含庫存、RowVersion）序列化出去，也讓 API 格式不受資料表變動影響
/// </summary>
public record ProductResponse(
    int Id, int StoreId, string Name, decimal Price, string Source, bool IsActive, List<RecipeItemResponse> Recipe,
    byte[] RowVersion)   // 修改時要送回來；JSON 中是 Base64 字串
{
    /// <summary>由 Entity 轉換；呼叫前必須已載入 Recipe 與其中的 Ingredient</summary>
    public static ProductResponse From(Product p) => new(
        p.Id, p.StoreId, p.Name, p.Price, p.Source.ToString(), p.IsActive,
        p.Recipe.OrderBy(r => r.IngredientId)
            .Select(r => new RecipeItemResponse(r.IngredientId, r.Ingredient!.Name, r.Ingredient.Unit, r.Quantity))
            .ToList(),
        p.RowVersion);
}

/// <summary>配方項目的回應：附上食材名稱與單位，前端不必再查一次食材</summary>
public record RecipeItemResponse(int IngredientId, string IngredientName, string Unit, decimal Quantity);
