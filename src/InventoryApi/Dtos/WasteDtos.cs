using System.ComponentModel.DataAnnotations;
using InventoryApi.Models;

namespace InventoryApi.Dtos;

/// <summary>
/// 登記損耗（POST /api/waste）：一次可以登記多項（例如打烊時把當天的損耗一起登記），全部成功或全部不扣
/// </summary>
public class WasteRequest : IValidatableObject
{
    /// <summary>老闆要指定門市；店長、員工一律用 Token 的門市（忽略這個值）</summary>
    public int? StoreId { get; set; }

    /// <summary>
    /// 請求編號（選填，建議前端每次按下「登記」時產生一個 GUID）：同一個編號重送時，回傳第一次的結果、不再扣庫存。
    /// 連點兩下或網路逾時後重送，庫存才不會被扣兩次（業界的冪等鍵 Idempotency Key）
    /// </summary>
    public Guid? RequestId { get; set; }

    [Required(ErrorMessage = "請提供損耗的品項")]
    [MinLength(1, ErrorMessage = "至少要有一項")]
    [MaxLength(50, ErrorMessage = "一次最多登記 50 項")]
    public List<WasteLineRequest>? Lines { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // 清單裡的 null（例如 {"lines":[null]}）不會被逐項驗證，要在這裡擋下，否則後面取欄位會變成 500
        if (Lines?.Any(l => l is null) == true)
            yield return new ValidationResult("損耗品項不能是空的", [nameof(Lines)]);
        // 全零的編號通常是用戶端忘了設定（不可為 null 的 Guid 預設值）：接受的話，之後每一次登記都會被當成重送
        if (RequestId == Guid.Empty)
            yield return new ValidationResult("requestId 不能是全零；請每次登記產生新的編號，或不要送這個欄位", [nameof(RequestId)]);
    }
}

/// <summary>損耗的一個品項</summary>
public class WasteLineRequest
{
    [Required(ErrorMessage = "請提供 ingredientId")]
    public int? IngredientId { get; set; }

    [Range(typeof(decimal), "0.01", "99999999", ErrorMessage = "損耗數量必須大於 0")]
    [DecimalPlaces(2)]                        // 對應資料庫 decimal(10,2)
    public decimal Quantity { get; set; }

    [Required(ErrorMessage = "請提供損耗原因 reason")]
    [AllowedValues(nameof(WasteReason.Expired), nameof(WasteReason.Dropped), nameof(WasteReason.PrepError),
        nameof(WasteReason.OverPrep), nameof(WasteReason.StaffMeal), nameof(WasteReason.Comp), nameof(WasteReason.Donation),
        ErrorMessage = "reason 只能是 Expired（過期腐壞）、Dropped（掉落污染）、PrepError（做錯重做）、OverPrep（備料過量）、" +
                       "StaffMeal（員工餐）、Comp（招待）、Donation（捐贈）")]
    public string? Reason { get; set; }

    [MaxLength(200, ErrorMessage = "備註最多 200 個字")]
    public string? Note { get; set; }
}

/// <summary>一筆損耗紀錄（登記的回應、GET /api/waste）</summary>
/// <param name="UnitCost">登記當時的單價；看不到金額的角色（員工）為 null</param>
/// <param name="Cost">損耗金額＝數量 × 當時單價；員工為 null</param>
public record WasteEntryResponse(
    int Id, int StoreId, int IngredientId, string IngredientName, string Unit,
    decimal Quantity, string Reason, string ReasonText, string? Note,
    decimal? UnitCost, decimal? Cost, DateTime CreatedAt, string? CreatedBy);

/// <summary>損耗紀錄列表（GET /api/waste）</summary>
/// <param name="Truncated">超過一次可以回傳的筆數（500）時為 true，請縮小期間或指定門市</param>
public record WasteListResponse(List<WasteEntryResponse> Items, bool Truncated);

/// <summary>損耗報表的一列：依原因</summary>
/// <param name="SharePercent">占期間損耗金額的 %</param>
public record WasteByReasonRow(string Reason, string ReasonText, int Entries, decimal Cost, decimal? SharePercent);

/// <summary>損耗報表的一列：依食材（同一食材不同原因合計）</summary>
public record WasteByIngredientRow(int IngredientId, int StoreId, string Name, string Unit, decimal Quantity, decimal Cost);

/// <summary>
/// 損耗報表（GET /api/reports/waste）：金額依原因、食材統計，並和營業額比較（損耗占營業額）
/// </summary>
public record WasteReportResponse(
    decimal TotalCost, decimal Sales, decimal? WastePercentOfSales,
    List<WasteByReasonRow> ByReason, List<WasteByIngredientRow> ByIngredient);
