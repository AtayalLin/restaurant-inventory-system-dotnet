using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Models;

/// <summary>
/// 盤點單（PR 2-11，設計文件 3.9 節）：一次盤點（全盤或只盤指定的食材），確認後依差異調整庫存。
/// </summary>
/// <remarks>
/// 流程：開始（盤點中）→ 輸入數量（可以分好幾次、好幾個人）→ 送出（待確認）→ 確認（已完成，調整庫存）。
/// 待確認時可以退回重盤；完成以前都可以取消（不調整庫存）。同一家門市同時只能有一張進行中的盤點。
/// </remarks>
public class InventoryCount
{
    public int Id { get; set; }
    public int StoreId { get; set; }
    public InventoryCountScope Scope { get; set; }
    public InventoryCountStatus Status { get; set; } = InventoryCountStatus.InProgress;

    [MaxLength(200)]
    public string? Note { get; set; }

    public int StartedByUserId { get; set; }
    public AppUser? StartedBy { get; set; }
    public DateTime StartedAt { get; set; }

    public int? SubmittedByUserId { get; set; }
    public AppUser? SubmittedBy { get; set; }
    public DateTime? SubmittedAt { get; set; }

    public int? ConfirmedByUserId { get; set; }
    public AppUser? ConfirmedBy { get; set; }
    public DateTime? ConfirmedAt { get; set; }

    /// <summary>確認的人也是輸入數量或送出的人（內控：盤點與核對最好分開；小店允許但標記，見設計文件 3.9）</summary>
    public bool ConfirmedByCounter { get; set; }

    /// <summary>最後一次退回重盤的人與時間；退回之後的實際盤點時間不能早於這個時間（退回之前數的不算重盤）</summary>
    public int? ReturnedByUserId { get; set; }
    public DateTime? ReturnedAt { get; set; }

    /// <summary>最後一次退回重盤的原因（另外保存，之後取消不會蓋掉）</summary>
    [MaxLength(200)]
    public string? ReturnReason { get; set; }

    /// <summary>退回重盤或取消的原因（最後一次）</summary>
    [MaxLength(200)]
    public string? ReturnOrCancelReason { get; set; }

    public int? CancelledByUserId { get; set; }
    public DateTime? CancelledAt { get; set; }

    /// <summary>
    /// 狀態改變（送出、退回、確認、取消）與輸入數量時都會改變；確認時要帶上看到的版本號，退回、取消可以帶
    /// </summary>
    [Timestamp]
    public byte[] RowVersion { get; set; } = [];

    /// <summary>最後一次狀態改變的時間</summary>
    public DateTime UpdatedAt { get; set; }

    /// <summary>
    /// 需要老闆：送出時差異曾經超過門檻，或（有設門檻時）盤點中有人改過別人輸入的數量。之後確認或取消都要老闆，
    /// 不會因為退回、改數量而解除。否則店長可以照系統庫存改數量讓差異歸零，再自己取消或確認，老闆不會知道
    /// </summary>
    public bool OwnerApprovalRequired { get; set; }

    public List<InventoryCountLine> Lines { get; set; } = [];

    /// <summary>曾經輸入數量或送出的人（全部，不會因為別人重新輸入或退回而消失）：「盤點與確認分開」用這份名單判斷</summary>
    public List<InventoryCountParticipant> Participants { get; set; } = [];
}

/// <summary>參與盤點的人（輸入數量或送出）</summary>
public class InventoryCountParticipant
{
    public int InventoryCountId { get; set; }
    public int UserId { get; set; }
}

/// <summary>盤點單的一項食材</summary>
public class InventoryCountLine
{
    public int Id { get; set; }
    public int InventoryCountId { get; set; }
    public int IngredientId { get; set; }
    public Ingredient? Ingredient { get; set; }

    /// <summary>實際數到的數量；還沒盤時為 null</summary>
    [Precision(10, 2)]
    public decimal? CountedQty { get; set; }

    /// <summary>
    /// 輸入數量「那一刻」的系統庫存（快照）。不是開始盤點時的庫存：盤點要花一段時間，
    /// 在數到這項食材之前的出餐，實物已經少了、系統也扣了；數完之後的出餐，實物和系統都會再少。
    /// 以輸入當下為準，差異＝盤點數量 − 快照，確認時「庫存 ＋ 差異」才不會蓋掉之後的異動
    /// </summary>
    [Precision(10, 2)]
    public decimal? SystemQty { get; set; }

    /// <summary>輸入數量當時的單價（差異金額用）</summary>
    [Precision(10, 4)]
    public decimal? UnitCost { get; set; }

    public int? CountedByUserId { get; set; }

    /// <summary>實際數到的時間（沒有指定時＝輸入當下）；系統數量是這個時間的庫存</summary>
    public DateTime? CountedAt { get; set; }

    /// <summary>
    /// 取快照時看得到的最後一筆庫存異動 Id。之後才提交、但時間不晚於 CountedAt 的異動（例如被盤點的鎖擋住、
    /// 等盤點寫完才寫入的出餐），在送出與確認時補進系統數量；補完把這個值往前推，重複執行不會重複補
    /// </summary>
    public int? SnapshotLogId { get; set; }
}

public enum InventoryCountScope
{
    Full,      // 全盤：門市的所有食材（月底結算用）
    Partial,   // 部分盤點：只盤指定的食材（例如每週盤高價、易壞的食材）
}

public enum InventoryCountStatus
{
    InProgress,   // 盤點中：可以輸入數量
    Submitted,    // 待確認：數量不能再改，店長確認或退回重盤
    Completed,    // 已完成：已依差異調整庫存
    Cancelled,    // 已取消：不調整庫存
}
