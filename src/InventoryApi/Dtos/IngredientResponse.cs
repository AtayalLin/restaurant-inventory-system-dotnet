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
/// 例外是盲盤（PR 2-11，見 InventoryCountService.StockVisibilityFor）：食材在進行中的盤點單上時，
/// 不能檢視盤點差異的人（員工）收到的 stock 與 suggestedOrderQty 為 null（建議叫貨量＝最大庫存量 − 庫存 − 在途，可以反推庫存），
/// stockHiddenForCount 為 true；盤點中連 belowSafetyStock 也是 false（否則透露庫存的範圍），待確認時保留（現場要知道該補什麼）。
/// </remarks>
public record IngredientResponse(
    int Id, int StoreId, string Name, string Unit,
    decimal? Stock, decimal SafetyStock, decimal MaxStockQty, decimal MinOrderQty, bool EnforceMinOrderQty,
    decimal? UnitCost,
    EffectiveStockLevelResponse StockLevel,
    decimal PendingQty,           // 待核准的叫貨量
    decimal InTransitQty,         // 已核准、還沒到貨的數量
    decimal? SuggestedOrderQty,   // 建議叫貨量；沒有設定最大庫存量時為 null
    bool BelowSafetyStock,
    bool StockHiddenForCount,     // 盲盤：盤點中，庫存暫時不顯示
    byte[] RowVersion)   // 修改時要送回來給樂觀鎖比對；JSON 中是 Base64 字串
{
    public static IngredientResponse From(Ingredient i, StockLevelSnapshot level, bool canSeeCost, StockVisibility visibility)
    {
        var hideNumbers = visibility != StockVisibility.Visible;
        return new(
            i.Id, i.StoreId, i.Name, i.Unit, hideNumbers ? null : i.Stock, i.SafetyStock, i.MaxStockQty, i.MinOrderQty, i.EnforceMinOrderQty,
            canSeeCost ? i.UnitCost : null,
            EffectiveStockLevelResponse.From(level),
            level.PendingQty, level.InTransitQty, hideNumbers ? null : level.SuggestedOrderQty,
            visibility != StockVisibility.Hidden && level.BelowSafetyStock,
            hideNumbers,
            i.RowVersion);
    }
}

/// <summary>盲盤時員工看得到多少庫存資訊（PR 2-11）</summary>
public enum StockVisibility
{
    Visible,         // 全部看得到
    NumbersHidden,   // 待確認：數字隱藏，保留「低於安全庫存」
    Hidden,          // 盤點中：全部隱藏
}
