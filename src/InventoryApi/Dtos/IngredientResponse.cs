using InventoryApi.Models;

namespace InventoryApi.Dtos;

/// <summary>
/// 食材的 API 回應。欄位名稱與原本直接回傳 Entity 時相同，既有的前端不需要修改。
/// </summary>
/// <remarks>
/// 改用 DTO 的原因：單價屬於財務資訊，員工不應看到（設計文件第 2 節），
/// 直接回傳 Entity 時無法依角色隱藏欄位。員工收到的 unitCost 一律為 null。
/// </remarks>
public record IngredientResponse(
    int Id, int StoreId, string Name, string Unit,
    decimal Stock, decimal SafetyStock, decimal MinOrderQty, bool EnforceMinOrderQty,
    decimal? UnitCost,
    byte[] RowVersion)   // 修改時要送回來給樂觀鎖比對；JSON 中是 Base64 字串
{
    public static IngredientResponse From(Ingredient i, bool canSeeCost) => new(
        i.Id, i.StoreId, i.Name, i.Unit, i.Stock, i.SafetyStock, i.MinOrderQty, i.EnforceMinOrderQty,
        canSeeCost ? i.UnitCost : null,
        i.RowVersion);
}
