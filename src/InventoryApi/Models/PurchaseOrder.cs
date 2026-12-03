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

    // 最後送出時間：建立或修改（修改等於重新送出）的時間，用來計算「本週累計」（防拆單）。
    // 獨立成一個欄位並建立索引，而不是在查詢裡寫 UpdatedAt ?? CreatedAt：那種條件用不到索引，
    // 會掃描整個門市的歷史單據，而這個查詢是在門市鎖裡執行的，掃描越久、其他人等越久
    public DateTime SubmittedAt { get; set; }

    public int? UpdatedByUserId { get; set; }         // 最後一次修改
    public AppUser? UpdatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }

    public int? ApprovedByUserId { get; set; }
    public AppUser? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }

    // 核准者「當時」的角色（PR 2-5b）：Owner 或 Manager。拆單標記要找「店長自行核准」的單；
    // 如果讀使用者目前的角色，店長升職或老闆降職後，過去的單就會被算錯
    [MaxLength(20)]
    public string? ApprovedByRole { get; set; }

    public int? CancelledByUserId { get; set; }
    public AppUser? CancelledBy { get; set; }
    public DateTime? CancelledAt { get; set; }

    [MaxLength(200)]
    public string? CancelReason { get; set; }

    // 短收結案（PR 2-4）：供應商確定不會再送，未到的數量不再視為在途；結案是永久的
    public int? ClosedByUserId { get; set; }
    public AppUser? ClosedBy { get; set; }
    public DateTime? ClosedAt { get; set; }

    [MaxLength(200)]
    public string? CloseReason { get; set; }

    // ---------- 核准判斷（PR 2-3）：建單或修改時依核准規則判斷後固定下來 ----------

    // 誰可以核准：Manager＝店長可以自行核准；Owner＝只有老闆能核准。
    // 判斷結果固定在單據上：老闆事後改規則，不會讓已送出的單據結果改變
    public ApprovalLevel ApprovalLevel { get; set; } = ApprovalLevel.Owner;

    // 判斷理由（例如「金額 8,200 元超過單張上限 5,000 元（平常規則）」），稽核時查得到依據。
    // 理由裡寫了當時的上限數值，所以規則之後被修改或刪除，仍看得出當時是依什麼判斷的
    [MaxLength(500)]
    public string? ApprovalReason { get; set; }

    // 套用的規則；沒有規則或老闆直接建立時為 null。
    // 規則採軟刪除（StoreApprovalPolicy.DeletedAt），這個參照一直保留，不會因為刪除規則而被清空。
    // 注意：規則有全域查詢篩選（排除已刪除），要查已刪除的規則內容時需使用 IgnoreQueryFilters()
    public int? AppliedPolicyId { get; set; }

    // 超收容差 %（PR 2-4）：送出（建立或修改）時從當天有效的核准規則複製過來，收貨時用這個值判斷。
    // 業界做法（Oracle）：容差在建立叫貨單時帶到單上，單上的值優先於門市設定；
    // 與核准判斷相同，老闆事後改規則，不會改變已送出的單可以收多少。沒有規則時為 0（不允許超收）
    [Microsoft.EntityFrameworkCore.Precision(5, 2)]
    public decimal OverReceiptTolerancePercent { get; set; }

    // 送出時套用規則的單張上限（PR 2-5b）：與容差相同，送出時固定到單上。
    // 拆單標記用這個值判斷；規則之後被修改（直接覆寫同一筆），過去的判斷依據不會跟著變。沒有規則時為 null
    [Microsoft.EntityFrameworkCore.Precision(12, 2)]
    public decimal? ApprovalMaxOrderAmount { get; set; }

    public List<PurchaseOrderLine> Lines { get; set; } = [];

    // 樂觀鎖：修改與核准都必須帶上讀取時的版本號。
    // 核准帶版本號的原因：老闆核准的必須是他看到的內容；若期間店長改了數量，核准會得到 409
    [Timestamp]
    public byte[] RowVersion { get; set; } = null!;

    // ---------- 狀態轉換：成功回傳 null，不允許時回傳原因（狀態不變） ----------

    /// <summary>能不能核准（不改變任何資料）：只有待核准的單可以核准；不行時回傳原因</summary>
    public string? CheckCanApprove() =>
        Status == PurchaseOrderStatus.Pending
            ? null
            : $"這張叫貨單目前為「{StatusText(Status)}」，只有待核准的叫貨單可以核准";

    /// <summary>核准：只有待核准的單可以核准；一併記下核准者當時的角色</summary>
    public string? Approve(int userId, string approverRole, DateTime now)
    {
        if (CheckCanApprove() is { } error)
            return error;

        Status = PurchaseOrderStatus.Approved;
        ApprovedByUserId = userId;
        ApprovedByRole = approverRole;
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
            ApprovedByRole = null;
            ApprovedAt = null;
        }
        UpdatedByUserId = userId;
        UpdatedAt = now;
        SubmittedAt = now;   // 修改等於重新送出
        return null;
    }

    /// <summary>能不能收貨：已核准、部分到貨的單可以收貨；不行時回傳原因</summary>
    public string? CheckCanReceive() =>
        Status is PurchaseOrderStatus.Approved or PurchaseOrderStatus.PartiallyReceived
            ? null
            : $"這張叫貨單目前為「{StatusText(Status)}」，只有已核准或部分到貨的叫貨單可以收貨";

    /// <summary>這一項最多可以累計實收多少：叫貨數量 ×（1 ＋ 超收容差%）</summary>
    public decimal MaxReceivableQty(PurchaseOrderLine line) =>
        line.OrderedQty * (1 + OverReceiptTolerancePercent / 100m);

    /// <summary>
    /// 依各項的已收數量更新狀態：每一項都收齊（含容差內的超收）＝已到齊；有收到一部分＝部分到貨；
    /// 完全沒收到（例如整批拒收）則維持原狀，供應商補送後再收
    /// </summary>
    public void RefreshReceiptStatus()
    {
        if (Lines.All(l => l.ReceivedQty >= l.OrderedQty))
            Status = PurchaseOrderStatus.Received;
        else if (Lines.Any(l => l.ReceivedQty > 0))
            Status = PurchaseOrderStatus.PartiallyReceived;
    }

    /// <summary>
    /// 短收結案：已核准、部分到貨的單可以結案，必須填原因（由 API 的欄位驗證要求）。
    /// 結案是永久的：之後不能再收貨，未到的數量也不再視為在途（參考 Oracle 餐飲後台的做法）
    /// </summary>
    public string? Close(int userId, DateTime now, string reason)
    {
        // 待核准的單還沒送給供應商，應該取消而不是結案
        if (Status is not (PurchaseOrderStatus.Approved or PurchaseOrderStatus.PartiallyReceived))
            return $"這張叫貨單目前為「{StatusText(Status)}」，只有已核准或部分到貨的叫貨單可以結案";

        Status = PurchaseOrderStatus.Closed;
        ClosedByUserId = userId;
        ClosedAt = now;
        CloseReason = reason;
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
