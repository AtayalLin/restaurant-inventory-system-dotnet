using InventoryApi.Models;
using InventoryApi.Services;

namespace InventoryApi.Dtos;

/// <summary>
/// 食材的 API 回應。欄位名稱與原本直接回傳 Entity 時相同，既有的前端不需要修改。
/// </summary>
/// <remarks>
/// 改用 DTO 的原因：單價屬於財務資訊，員工不應看到（設計文件第 2 節），
/// 直接回傳 Entity 時無法依角色隱藏欄位。員工收到的 unitCost 一律為 null。
/// PR 2-3b 加入庫存標準量：safetyStock、maxStockQty 是「平常值」；stockLevel 是「今天有效的值」
/// （活動期間是活動的值）。建議叫貨量與是否低於安全庫存，都以今天有效的值計算。
/// 數量不是財務資訊，員工也看得到（現場人員需要知道該補多少貨）。
/// </remarks>
public record IngredientResponse(
    int Id, int StoreId, string Name, string Unit,
    decimal Stock, decimal SafetyStock, decimal MaxStockQty, decimal MinOrderQty, bool EnforceMinOrderQty,
    decimal? UnitCost,
    EffectiveStockLevelResponse StockLevel,
    decimal PendingQty,           // 待核准的叫貨量
    decimal InTransitQty,         // 已核准、還沒到貨的數量
    decimal? SuggestedOrderQty,   // 建議叫貨量；沒有設定最大庫存量時為 null
    bool BelowSafetyStock,
    byte[] RowVersion)   // 修改時要送回來給樂觀鎖比對；JSON 中是 Base64 字串
{
    public static IngredientResponse From(Ingredient i, StockLevelSnapshot level, bool canSeeCost) => new(
        i.Id, i.StoreId, i.Name, i.Unit, i.Stock, i.SafetyStock, i.MaxStockQty, i.MinOrderQty, i.EnforceMinOrderQty,
        canSeeCost ? i.UnitCost : null,
        EffectiveStockLevelResponse.From(level),
        level.PendingQty, level.InTransitQty, level.SuggestedOrderQty, level.BelowSafetyStock,
        i.RowVersion);
}
