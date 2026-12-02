using System.ComponentModel.DataAnnotations;
using InventoryApi.Models;

namespace InventoryApi.Dtos;

/// <summary>叫貨單的內容（建立與修改共用）：備註與品項</summary>
public class PurchaseOrderContent
{
    [MaxLength(200)]
    public string? Note { get; set; }

    // 修改時也是「整份取代」：送來的就是修改後的完整品項
    [MinLength(1, ErrorMessage = "叫貨單至少需要一個品項")]
    public List<PurchaseOrderLineRequest> Lines { get; set; } = [];
}

/// <summary>建立叫貨單（POST /api/purchase-orders）：內容＋門市</summary>
public class PurchaseOrderRequest : PurchaseOrderContent
{
    // 門市：店長一律以 Token 的門市為準，送來的值會被忽略（防止偽造）；
    // 老闆管理多家門市，建單時必須指定（PR 2-3）。只有建立時有這個欄位：叫貨單建立後不能搬到別家門市
    public int? StoreId { get; set; }
}

/// <summary>修改叫貨單（PUT /api/purchase-orders/{id}）：內容＋讀取時的版本號（門市不能修改）</summary>
public class PurchaseOrderUpdateRequest : PurchaseOrderContent
{
    [Required(ErrorMessage = "修改時必須提供 rowVersion")]
    public byte[]? RowVersion { get; set; }
}

/// <summary>叫貨單的一個品項</summary>
public class PurchaseOrderLineRequest
{
    public int IngredientId { get; set; }

    [Range(typeof(decimal), "0.01", "99999999", ErrorMessage = "叫貨數量必須大於 0")]
    [DecimalPlaces(2)]                        // 對應資料庫 decimal(10,2)
    public decimal Quantity { get; set; }
}

/// <summary>核准（POST /api/purchase-orders/{id}/approve）</summary>
public class ApprovePurchaseOrderRequest
{
    // 必須帶上檢視時的版本號：期間若被店長修改，核准會得到 409，老闆不會核准到自己沒看過的內容
    [Required(ErrorMessage = "核准時必須提供 rowVersion")]
    public byte[]? RowVersion { get; set; }
}

/// <summary>
/// 短收結案（POST /api/purchase-orders/{id}/close，PR 2-4）：供應商確定不會再送，必須填原因。
/// 與取消相同，不需要版本號；讀取到寫入之間若剛好有人收貨，仍由讀取時的版本號擋下並回 409
/// </summary>
public class ClosePurchaseOrderRequest
{
    // [Required] 也會擋下只有空白的字串
    [Required(ErrorMessage = "結案必須填寫原因，例如「供應商缺貨，剩下的不補」"), MaxLength(200)]
    public string Reason { get; set; } = "";
}

/// <summary>取消（POST /api/purchase-orders/{id}/cancel）：不需要版本號，任何版本都可以取消</summary>
public class CancelPurchaseOrderRequest
{
    [MaxLength(200)]
    public string? Reason { get; set; }
}

/// <summary>「誰、在什麼時候」做了某個操作</summary>
public record UserStamp(int UserId, string Username, DateTime At);

/// <summary>叫貨單的 API 回應。員工看不到單價與金額（unitCost、amount、totalAmount 為 null）</summary>
public record PurchaseOrderResponse(
    int Id, int StoreId, string Status, string? Note,
    UserStamp Created, UserStamp? Updated, UserStamp? Approved, UserStamp? Cancelled, string? CancelReason,
    UserStamp? Closed, string? CloseReason,          // 短收結案（PR 2-4）
    decimal OverReceiptTolerancePercent,             // 超收容差 %：送出時固定，收貨時依此判斷（PR 2-4）
    string ApprovalLevel,    // Manager＝店長可以自行核准；Owner＝需要老闆核准（PR 2-3）
    string? ApprovalReason,  // 判斷理由，含金額與上限：員工看不到（null）
    List<PurchaseOrderLineResponse> Lines,
    decimal? TotalAmount,
    List<string> Warnings,   // 例如「高麗菜 叫貨 1000g，低於最低訂購量 3000g」；只有還能修改的單才提醒
    byte[] RowVersion)       // 修改與核准時要送回來；JSON 中是 Base64 字串
{
    /// <summary>由 Entity 轉換；呼叫前必須已載入品項的食材，以及四個操作者</summary>
    /// <param name="extraWarnings">需要查詢其他資料才能產生的提醒，例如叫貨後超過最大庫存量（PR 2-3b，只在建立與修改時計算）</param>
    public static PurchaseOrderResponse From(PurchaseOrder o, bool canSeeCost, IEnumerable<string>? extraWarnings = null)
    {
        // 最低訂購量的提醒只對「還能修改」的單有意義（待核准、已核准）；
        // 已取消或已開始收貨的單改不了，顯示提醒只會讓舊單看起來像有問題
        var checkMinimum = o.Status is PurchaseOrderStatus.Pending or PurchaseOrderStatus.Approved;

        var lines = o.Lines.OrderBy(l => l.IngredientId)
            .Select(l => PurchaseOrderLineResponse.From(l, canSeeCost, checkMinimum)).ToList();

        // 先加總精確金額再四捨五入到小數 2 位，避免逐項四捨五入後累積誤差
        decimal? total = canSeeCost ? RoundMoney(o.Lines.Sum(l => l.OrderedQty * l.UnitCost)) : null;

        var warnings = o.Lines.Where(l => checkMinimum && PurchaseOrderLineResponse.IsBelowMinOrderQty(l))
            .OrderBy(l => l.IngredientId)
            .Select(l => $"{l.Ingredient!.Name} 叫貨 {l.OrderedQty:0.##}{l.Ingredient.Unit}，" +
                         $"低於最低訂購量 {l.Ingredient.MinOrderQty:0.##}{l.Ingredient.Unit}")
            .Concat(extraWarnings ?? [])
            .ToList();

        return new(o.Id, o.StoreId, o.Status.ToString(), o.Note,
            new UserStamp(o.CreatedByUserId, o.CreatedBy?.Username ?? "", o.CreatedAt),
            Stamp(o.UpdatedByUserId, o.UpdatedBy, o.UpdatedAt),
            Stamp(o.ApprovedByUserId, o.ApprovedBy, o.ApprovedAt),
            Stamp(o.CancelledByUserId, o.CancelledBy, o.CancelledAt),
            o.CancelReason,
            Stamp(o.ClosedByUserId, o.ClosedBy, o.ClosedAt),
            o.CloseReason,
            o.OverReceiptTolerancePercent,
            o.ApprovalLevel.ToString(), canSeeCost ? o.ApprovalReason : null,
            lines, total, warnings, o.RowVersion);
    }

    /// <summary>金額四捨五入到小數 2 位（顯示用）；核准規則（PR 2-3）會用未四捨五入的精確值判斷</summary>
    public static decimal RoundMoney(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);

    private static UserStamp? Stamp(int? userId, AppUser? user, DateTime? at) =>
        userId is int id && at is DateTime time ? new UserStamp(id, user?.Username ?? "", time) : null;
}

/// <summary>叫貨單品項的回應：附上食材名稱與單位，前端不必再查一次食材</summary>
public record PurchaseOrderLineResponse(
    int IngredientId, string IngredientName, string Unit,
    decimal OrderedQty, decimal ReceivedQty,
    decimal? UnitCost, decimal? Amount,
    bool BelowMinOrderQty)
{
    public static PurchaseOrderLineResponse From(PurchaseOrderLine l, bool canSeeCost, bool checkMinimum) => new(
        l.IngredientId, l.Ingredient!.Name, l.Ingredient.Unit,
        l.OrderedQty, l.ReceivedQty,
        canSeeCost ? l.UnitCost : null,
        canSeeCost ? PurchaseOrderResponse.RoundMoney(l.OrderedQty * l.UnitCost) : null,
        checkMinimum && IsBelowMinOrderQty(l));

    /// <summary>
    /// 叫貨數量是否低於食材目前的最低訂購量。以食材的「現值」判斷：
    /// 總部調高門檻後，還沒收貨的單會跟著出現提醒，店長可以據此修改
    /// </summary>
    public static bool IsBelowMinOrderQty(PurchaseOrderLine l) => l.OrderedQty < l.Ingredient!.MinOrderQty;
}
