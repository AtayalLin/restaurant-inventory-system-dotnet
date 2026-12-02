using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Models;

/// <summary>
/// 庫存標準量的修改紀錄（PR 2-3b，設計文件 3.6）：誰、什麼時候、把哪一項食材的安全庫存與最大庫存量從多少改成多少。
/// </summary>
/// <remarks>
/// 標準量交給門市維護，老闆需要查得到「誰把哪個量改大了」，才放心授權。
/// 食材名稱、活動名稱與期間都另外存一份：食材或活動刪除後，紀錄仍然看得懂（外鍵設為 null，紀錄保留）。
/// Old 為 null 代表「之前沒有」（例如活動新增），New 為 null 代表「之後沒有」（例如活動刪除）。
/// </remarks>
public class StockLevelChangeLog
{
    public int Id { get; set; }

    public int StoreId { get; set; }

    public int? IngredientId { get; set; }      // 食材刪除後設為 null
    public Ingredient? Ingredient { get; set; }
    [MaxLength(100)]
    public string IngredientName { get; set; } = "";

    public int? CampaignId { get; set; }        // 平常值的修改為 null；活動刪除後也設為 null
    public StockLevelCampaign? Campaign { get; set; }
    [MaxLength(100)]
    public string? CampaignName { get; set; }
    public DateOnly? CampaignStartDate { get; set; }
    public DateOnly? CampaignEndDate { get; set; }

    public StockLevelChangeAction Action { get; set; }

    [Precision(10, 2)] public decimal? OldSafetyStock { get; set; }
    [Precision(10, 2)] public decimal? NewSafetyStock { get; set; }
    [Precision(10, 2)] public decimal? OldMaxStockQty { get; set; }
    [Precision(10, 2)] public decimal? NewMaxStockQty { get; set; }

    public int ChangedByUserId { get; set; }
    public AppUser? ChangedBy { get; set; }
    public DateTime ChangedAt { get; set; }
}

/// <summary>修改的來源</summary>
public enum StockLevelChangeAction
{
    IngredientCreated,   // 新增食材時設定的初始值
    IngredientUpdated,   // 修改食材的平常值
    CampaignCreated,
    CampaignUpdated,
    CampaignDeleted,
}
