using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Models;

/// <summary>
/// 門市的叫貨核准規則（PR 2-3）：老闆（總部）設定，店長唯讀。
/// </summary>
/// <remarks>
/// 分工原則（設計文件 3.2）：核准只看「金額」，由總部控管；「數量」交給店長維護。
/// - 平常規則：StartDate、EndDate 都是 null，每家門市最多一條
/// - 活動規則：有起訖日期（台灣日期，含當天），期間內優先於平常規則，到期自動不再套用；同一門市的活動期間不可重疊
/// 老闆可以一次替多家門市建立同樣的規則，每家門市各存一筆，之後可以個別調整。
/// </remarks>
public class StoreApprovalPolicy
{
    public int Id { get; set; }

    public int StoreId { get; set; }

    [MaxLength(100)]
    public string? Name { get; set; }                     // 例如「台北限定餐點」，方便辨識活動規則

    // 單張叫貨單的金額上限：以內店長可以自行核准，超過要老闆核准
    [Precision(12, 2)]
    public decimal MaxOrderAmount { get; set; }

    // 每週累計上限（選填，防拆單）：本週店長可核准的單據金額加上這張單，超過就要老闆核准
    [Precision(12, 2)]
    public decimal? MaxWeeklyAmount { get; set; }

    // 超收容差 %（PR 2-4 收貨時使用）：每一項累計實收 ≤ 叫貨數量 ×（1 + 容差%）
    [Precision(5, 2)]
    public decimal OverReceiptTolerancePercent { get; set; }

    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }

    public int CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; }
    public int? UpdatedByUserId { get; set; }
    public DateTime? UpdatedAt { get; set; }

    // 軟刪除：刪除時只記錄時間與操作者，資料保留下來。
    // 叫貨單記錄了套用的是哪一條規則（稽核用）；真的刪除的話，要嘛得清空叫貨單上的參照（會改變叫貨單的版本號，
    // 正在檢視那張單的人按核准會得到 409），要嘛擋住刪除。保留資料，日後也查得到當時的規則內容
    public int? DeletedByUserId { get; set; }
    public DateTime? DeletedAt { get; set; }

    // 樂觀鎖：修改規則時必須帶上讀取時的版本號
    [Timestamp]
    public byte[] RowVersion { get; set; } = null!;

    /// <summary>是否為平常規則（沒有期間限制）</summary>
    public bool IsDefault => StartDate is null && EndDate is null;

    /// <summary>某一天（台灣日期）是否在活動期間內；平常規則永遠回傳 false</summary>
    public bool IsActiveOn(DateOnly date) =>
        StartDate is DateOnly start && EndDate is DateOnly end && start <= date && date <= end;
}

/// <summary>叫貨單的核准層級：建單（或修改）時依核准規則判斷後固定下來</summary>
public enum ApprovalLevel
{
    Manager,   // 規則內：店長可以自行核准（老闆也可以）
    Owner,     // 超出規則、沒有規則、或老闆自己建立：只有老闆能核准
}
