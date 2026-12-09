using InventoryApi.Models;

namespace InventoryApi.Services;

/// <summary>
/// 某項食材「今天」的庫存標準量與建議叫貨量（PR 2-3b，設計文件 3.6）。純計算，不需要資料庫，可以直接做單元測試。
/// </summary>
/// <param name="SafetyStock">今天有效的安全庫存（活動期間是活動的值）</param>
/// <param name="MaxStockQty">今天有效的最大庫存量；0＝未設定</param>
/// <param name="CampaignId">套用中的庫存活動；沒有活動時為 null</param>
/// <param name="PendingQty">待核准的叫貨量（還沒送給供應商，但已經叫了）</param>
/// <param name="InTransitQty">已核准、還沒到貨的數量（含部分到貨單的未到數量）</param>
/// <param name="SuggestedOrderQty">建議叫貨量；沒有設定最大庫存量時為 null</param>
public record StockLevelSnapshot(
    decimal SafetyStock, decimal MaxStockQty, int? CampaignId, string? CampaignName,
    decimal PendingQty, decimal InTransitQty, decimal? SuggestedOrderQty, bool BelowSafetyStock)
{
    /// <param name="activeItem">今天有效的庫存活動中，這項食材的設定（必須已載入 Campaign）；沒有活動時為 null</param>
    public static StockLevelSnapshot Create(Ingredient ingredient, StockLevelCampaignItem? activeItem,
        decimal pendingQty, decimal inTransitQty)
    {
        // 活動期間套用活動的值，期間外回到食材的平常值
        var safety = activeItem?.SafetyStock ?? ingredient.SafetyStock;
        var max = activeItem?.MaxStockQty ?? ingredient.MaxStockQty;

        // 建議叫貨量＝最大庫存量 − 現有庫存 − 未到貨數量。
        // 待核准的單也扣掉（業界做法：Oracle 的最大最小量規劃把請購單也算進已叫數量），否則店長會重複叫貨；
        // 回應中把待核准與已核准在途分開，店長看得出哪些已經送給供應商
        decimal? suggested = max > 0
            ? Math.Max(0, max - ingredient.Stock - pendingQty - inTransitQty)
            : null;

        return new StockLevelSnapshot(safety, max, activeItem?.Campaign?.Id, activeItem?.Campaign?.Name,
            pendingQty, inTransitQty, suggested, ingredient.Stock < safety);
    }
}
