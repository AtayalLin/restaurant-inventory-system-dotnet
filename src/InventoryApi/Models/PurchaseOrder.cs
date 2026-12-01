using System.ComponentModel.DataAnnotations;

namespace InventoryApi.Models;

/// <summary>
/// 叫貨單：店長向供應商叫貨的單據（PR 2-2）。
/// </summary>
/// <remarks>
/// 狀態轉換規則集中寫在這個類別的方法裡（Approve、Cancel、BeginRevision），不散落在 Service 或 Controller：
/// 規則只有一份，而且不需要資料庫就能單元測試（tests/InventoryApi.Tests/PurchaseOrderStateTests.cs）。
/// 完整狀態圖見 docs/phase2-purchasing-design.md 3.1 節。
/// </remarks>
public class PurchaseOrder
{
    public int Id { get; set; }

    public int StoreId { get; set; }

    // 資料庫存成字串（"Pending"），直接查資料表也看得懂；預設值 Pending 是權限最低、最安全的狀態
    public PurchaseOrderStatus Status { get; set; } = PurchaseOrderStatus.Pending;

    [MaxLength(200)]
    public string? Note { get; set; }                 // 備註，例如「週末備貨」

    // ---------- 誰、在什麼時候做了什麼（稽核用；時間一律存 UTC） ----------

    public int CreatedByUserId { get; set; }
    public AppUser? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }

    public int? UpdatedByUserId { get; set; }         // 最後一次修改
    public AppUser? UpdatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }

    public int? ApprovedByUserId { get; set; }
    public AppUser? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }

    public int? CancelledByUserId { get; set; }
    public AppUser? CancelledBy { get; set; }
    public DateTime? CancelledAt { get; set; }

    [MaxLength(200)]
    public string? CancelReason { get; set; }

    public List<PurchaseOrderLine> Lines { get; set; } = [];

    // 樂觀鎖：修改與核准都必須帶上讀取時的版本號。
    // 核准帶版本號的原因：老闆核准的必須是他看到的內容；若期間店長改了數量，核准會得到 409
    [Timestamp]
    public byte[] RowVersion { get; set; } = null!;

    // ---------- 狀態轉換：成功回傳 null，不允許時回傳原因（狀態不變） ----------

    /// <summary>核准：只有待核准的單可以核准</summary>
    public string? Approve(int userId, DateTime now)
    {
        if (Status != PurchaseOrderStatus.Pending)
            return $"這張叫貨單目前為「{StatusText(Status)}」，只有待核准的叫貨單可以核准";

        Status = PurchaseOrderStatus.Approved;
        ApprovedByUserId = userId;
        ApprovedAt = now;
        return null;
    }

    /// <summary>取消：待核准、已核准（尚未收貨）的單可以取消</summary>
    public string? Cancel(int userId, DateTime now, string? reason)
    {
        // 已有貨入庫的單不能取消：庫存已經加上去，取消會造成帳實不符，只能結案（PR 2-4）
        if (Status is not (PurchaseOrderStatus.Pending or PurchaseOrderStatus.Approved))
            return $"這張叫貨單目前為「{StatusText(Status)}」，只有待核准或已核准、尚未收貨的叫貨單可以取消";

        Status = PurchaseOrderStatus.Cancelled;
        CancelledByUserId = userId;
        CancelledAt = now;
        CancelReason = reason;
        return null;
    }

    /// <summary>
    /// 開始修改：待核准的單直接修改；已核准的單修改後退回待核准，需要重新核准；開始收貨後不能修改
    /// </summary>
    public string? BeginRevision(int userId, DateTime now)
    {
        if (Status is not (PurchaseOrderStatus.Pending or PurchaseOrderStatus.Approved))
            return $"這張叫貨單目前為「{StatusText(Status)}」，只有待核准或已核准、尚未收貨的叫貨單可以修改";

        // 已核准的單內容變了，原本的核准不再有效（業界做法：HotSchedules、Precoro、NetSuite 皆同）
        if (Status == PurchaseOrderStatus.Approved)
        {
            Status = PurchaseOrderStatus.Pending;
            ApprovedByUserId = null;
            ApprovedAt = null;
        }
        UpdatedByUserId = userId;
        UpdatedAt = now;
        return null;
    }

    /// <summary>狀態的中文名稱，用於錯誤訊息</summary>
    public static string StatusText(PurchaseOrderStatus status) => status switch
    {
        PurchaseOrderStatus.Pending => "待核准",
        PurchaseOrderStatus.Approved => "已核准",
        PurchaseOrderStatus.PartiallyReceived => "部分到貨",
        PurchaseOrderStatus.Received => "已到齊",
        PurchaseOrderStatus.Closed => "短收結案",
        PurchaseOrderStatus.Cancelled => "已取消",
        _ => status.ToString(),
    };
}

/// <summary>叫貨單狀態（PR 2-2 使用前兩種與 Cancelled，收貨與結案在 PR 2-4）</summary>
public enum PurchaseOrderStatus
{
    Pending,             // 待核准
    Approved,            // 已核准
    PartiallyReceived,   // 部分到貨
    Received,            // 已到齊
    Closed,              // 短收結案
    Cancelled,           // 已取消
}

/// <summary>叫貨單的一個品項：叫什麼、叫多少、已收多少、建單當下的單價</summary>
public class PurchaseOrderLine
{
    public int Id { get; set; }

    public int PurchaseOrderId { get; set; }

    public int IngredientId { get; set; }
    public Ingredient? Ingredient { get; set; }

    [Microsoft.EntityFrameworkCore.Precision(10, 2)]
    public decimal OrderedQty { get; set; }           // 叫貨數量

    [Microsoft.EntityFrameworkCore.Precision(10, 2)]
    public decimal ReceivedQty { get; set; }          // 累計實收數量（PR 2-4 收貨時累加）

    // 建單（或修改）當下的食材單價：之後食材漲價，也不會改變這張單的金額
    [Microsoft.EntityFrameworkCore.Precision(10, 4)]
    public decimal UnitCost { get; set; }
}
