using System.ComponentModel.DataAnnotations;

namespace InventoryApi.Models;

/// <summary>
/// 期間結算（PR 2-12，設計文件 3.9）：一家門市的一個報表期間結算之後，差異報表的數字固定下來
/// （存成快照），已經給老闆看過的月報不會因為之後補登資料而改變。業界的「關帳」做法。
/// </summary>
public class PeriodClosing
{
    public int Id { get; set; }
    public int StoreId { get; set; }

    /// <summary>期間的第一天與最後一天（台灣日期，含當天）</summary>
    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }

    public int ClosedByUserId { get; set; }
    public AppUser? ClosedBy { get; set; }
    public DateTime ClosedAt { get; set; }

    /// <summary>結算當下的差異報表（JSON）：之後查詢這個期間一律回傳它</summary>
    [Required]
    public string SnapshotJson { get; set; } = "";
}
