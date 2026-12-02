using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Models;

/// <summary>
/// 庫存活動（PR 2-3b，設計文件 3.6）：店長為年節、尾牙、促銷等期間，暫時調高（或調低）多項食材的
/// 安全庫存與最大庫存量。期間內套用活動的值，到期自動回到食材的平常值，不需要排程，也不會忘記改回來。
/// </summary>
/// <remarks>
/// - 一個活動屬於一家門市（食材本來就屬於門市），可以包含多項食材
/// - 同一項食材的活動期間不可重疊，否則同一天會有兩組標準量，無法判斷要套用哪一組
/// - 刪除是真的刪除：沒有其他單據指向活動；刪除前的內容已寫進修改紀錄（StockLevelChangeLog），稽核時查得到
/// </remarks>
public class StockLevelCampaign
{
    public int Id { get; set; }

    public int StoreId { get; set; }
    public Store? Store { get; set; }

    [MaxLength(100)]
    public string Name { get; set; } = "";

    // 期間以台灣日期計算，兩端都包含在內
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }

    public List<StockLevelCampaignItem> Items { get; set; } = [];

    public int CreatedByUserId { get; set; }
    public AppUser? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }

    public int? UpdatedByUserId { get; set; }
    public AppUser? UpdatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }

    [Timestamp]
    public byte[] RowVersion { get; set; } = null!;

    /// <summary>這一天（台灣日期）是否在活動期間內</summary>
    public bool IsActiveOn(DateOnly date) => StartDate <= date && date <= EndDate;
}

/// <summary>庫存活動中的一項食材：活動期間要套用的安全庫存與最大庫存量</summary>
public class StockLevelCampaignItem
{
    public int Id { get; set; }

    public int CampaignId { get; set; }
    public StockLevelCampaign? Campaign { get; set; }

    public int IngredientId { get; set; }
    public Ingredient? Ingredient { get; set; }

    [Precision(10, 2)]
    public decimal SafetyStock { get; set; }

    // 活動一定要設定最大庫存量（大於 0）：活動的目的就是調整備貨量
    [Precision(10, 2)]
    public decimal MaxStockQty { get; set; }
}
