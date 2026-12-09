using System.ComponentModel.DataAnnotations;
using InventoryApi.Models;

namespace InventoryApi.Dtos;

/// <summary>收貨（POST /api/purchase-orders/{id}/receipts，PR 2-4）</summary>
public class GoodsReceiptRequest : IValidatableObject
{
    // 必須帶上叫貨單的版本號：連按兩次「確認收貨」或兩人同時收貨時，只有第一次會入庫，第二次回 409
    [Required(ErrorMessage = "收貨時必須提供叫貨單的 rowVersion")]
    public byte[]? RowVersion { get; set; }

    [MaxLength(200)]
    public string? Note { get; set; }

    // 只需要列出這次有到貨（或拒收）的品項，不必列出整張叫貨單
    [Required(ErrorMessage = "請列出這次收貨的品項"), MinLength(1, ErrorMessage = "收貨至少需要一個品項")]
    public List<GoodsReceiptLineRequest> Lines { get; set; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Lines.Any(l => l is null))
        {
            yield return new ValidationResult("收貨品項中有空白的項目", [nameof(Lines)]);
            yield break;
        }
        // 只比對有填的食材：沒填的已由 [Required] 回報，不要再多一條誤導的「重複」
        if (Lines.Where(l => l.IngredientId is not null).GroupBy(l => l.IngredientId).Any(g => g.Count() > 1))
            yield return new ValidationResult("同一次收貨中，同一項食材只能出現一次", [nameof(Lines)]);
    }
}

/// <summary>收貨的一項：實收（合格、入庫）與拒收（品質不符、退回供應商）分開填寫</summary>
public class GoodsReceiptLineRequest : IValidatableObject
{
    [Required(ErrorMessage = "請指定食材")]
    public int? IngredientId { get; set; }

    // 必填：漏送時回 400，而不是悄悄當成 0（實收 0 是「這項沒到」，和「忘了填」意思不同）
    [Required(ErrorMessage = "請輸入實收數量（沒有收到請填 0）")]
    [Range(typeof(decimal), "0", "99999999", ErrorMessage = "實收數量不可為負數")]
    [DecimalPlaces(2)]                        // 對應資料庫 decimal(10,2)
    public decimal? AcceptedQty { get; set; }

    [Range(typeof(decimal), "0", "99999999", ErrorMessage = "拒收數量不可為負數")]
    [DecimalPlaces(2)]
    public decimal RejectedQty { get; set; }

    [MaxLength(200)]
    public string? RejectReason { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (AcceptedQty + RejectedQty <= 0)
            yield return new ValidationResult("實收與拒收數量不可同時為 0", [nameof(AcceptedQty)]);
        // 拒收要有原因：之後向供應商要求折讓時有依據（業界做法：HotSchedules 每一項拒收都記錄原因）
        if (RejectedQty > 0 && string.IsNullOrWhiteSpace(RejectReason))
            yield return new ValidationResult("有拒收數量時必須填寫原因，例如「菜葉爛掉」", [nameof(RejectReason)]);
        // 沒有拒收卻填了原因：原因不會被保存，告訴使用者（可能是想拒收卻忘了填數量）；收貨的說明請寫在 note
        if (RejectedQty == 0 && !string.IsNullOrWhiteSpace(RejectReason))
            yield return new ValidationResult("沒有拒收數量時不需要拒收原因；收貨的說明請寫在備註（note）", [nameof(RejectReason)]);
    }
}

public record GoodsReceiptLineResponse(int IngredientId, string IngredientName, string Unit,
    decimal AcceptedQty, decimal RejectedQty, string? RejectReason);

/// <summary>
/// 收貨單的回應。附上叫貨單收貨後的狀態與版本號：前端不必再查一次，就能接著收下一批或結案。
/// 收貨單不含金額，員工也看得到（員工負責現場驗收）
/// </summary>
public record GoodsReceiptResponse(
    int Id, int PurchaseOrderId, int StoreId,
    UserStamp Received, string? Note,
    bool ReceivedByOrderer,   // 下單（建立或最後修改叫貨單）與收貨是同一人（允許，但標記起來供事後稽核）
    List<GoodsReceiptLineResponse> Lines,
    string PurchaseOrderStatus, byte[] PurchaseOrderRowVersion)
{
    /// <summary>由 Entity 轉換；呼叫前必須已載入收貨者與各項的食材</summary>
    public static GoodsReceiptResponse From(GoodsReceipt r, PurchaseOrderStatus orderStatus, byte[] orderRowVersion) => new(
        r.Id, r.PurchaseOrderId, r.StoreId,
        new UserStamp(r.ReceivedByUserId, r.ReceivedBy?.Username ?? "", r.ReceivedAt), r.Note,
        r.ReceivedByOrderer,
        r.Lines.OrderBy(l => l.IngredientId)
            .Select(l => new GoodsReceiptLineResponse(l.IngredientId, l.Ingredient?.Name ?? "", l.Ingredient?.Unit ?? "",
                l.AcceptedQty, l.RejectedQty, l.RejectReason))
            .ToList(),
        orderStatus.ToString(), orderRowVersion);
}
