using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Models;

/// <summary>商品：例如「高麗菜炒肉飯」，透過配方對應到多種食材</summary>
/// <remarks>
/// 權限規則（詳見 docs/phase2-purchasing-design.md 3.4 節）：
/// - 總部商品：只有老闆能改名稱、配方或刪除；店長只能調整門市售價與上下架，確保各店份量一致
/// - 店限定商品：店長可以完整管理
/// </remarks>
public class Product
{
    public int Id { get; set; }

    public int StoreId { get; set; }          // 所屬門市：總部商品也是「替某家門市建立的一筆」，售價可各店不同

    [MaxLength(100)]
    public string Name { get; set; } = "";

    [Precision(10, 2)]
    public decimal Price { get; set; }        // 門市售價；總部商品的售價店長也可以調整

    // 商品來源：決定店長能修改哪些欄位。資料庫存成字串（"Headquarters"），直接查資料表也看得懂。
    // required：建立 Product 時一定要明確指定來源，漏寫會編譯失敗。
    // 否則列舉的預設值 0 是 Headquarters（權限最高），漏寫時會悄悄變成只有老闆能改的總部商品
    public required ProductSource Source { get; set; }

    // 上下架：下架的商品不能出餐，但保留資料，報表與歷史紀錄才不會斷掉
    public bool IsActive { get; set; } = true;

    // 一對多：一個商品有多筆配方項目（EF Core 依 RecipeItem.ProductId 自動建立外鍵）
    public List<RecipeItem> Recipe { get; set; } = [];

    // 樂觀鎖（與 Ingredient 相同）：PUT 修改商品時必須送回讀取時的版本號，
    // 避免兩人同時編輯時，後送出的人把先送出的人的修改整份蓋掉。
    // 配方屬於商品的一部分：只改配方時，ProductService 也會強制更新商品列，讓版本號前進
    [Timestamp]
    public byte[] RowVersion { get; set; } = null!;
}

/// <summary>商品來源</summary>
public enum ProductSource
{
    Headquarters,     // 總部商品：老闆建立，配方由總部統一
    StoreExclusive,   // 店限定商品：店長建立，例如配合在地活動推出的品項
}
