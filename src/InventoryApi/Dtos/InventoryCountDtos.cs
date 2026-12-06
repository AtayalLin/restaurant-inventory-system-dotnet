using System.ComponentModel.DataAnnotations;
using InventoryApi.Models;

namespace InventoryApi.Dtos;

/// <summary>開始盤點（POST /api/inventory-counts）</summary>
public class StartInventoryCountRequest
{
    /// <summary>老闆要指定門市；店長一律用 Token 的門市</summary>
    public int? StoreId { get; set; }

    /// <summary>只盤這些食材（部分盤點，例如每週盤高價、易壞的食材）；不送＝全盤。空的清單回 400（不會變成全盤）</summary>
    [MinLength(1, ErrorMessage = "部分盤點至少要選一項食材；要全盤請不要送 ingredientIds")]
    [MaxLength(500, ErrorMessage = "部分盤點一次最多 500 項")]
    public List<int>? IngredientIds { get; set; }

    [MaxLength(200, ErrorMessage = "備註最多 200 個字")]
    public string? Note { get; set; }
}

/// <summary>輸入盤點數量（PUT /api/inventory-counts/{id}/lines）：可以分好幾次、只送部分品項；同一項重新輸入會覆蓋</summary>
public class CountLinesRequest : IValidatableObject
{
    [Required(ErrorMessage = "請提供盤點的品項")]
    [MinLength(1, ErrorMessage = "至少要有一項")]
    [MaxLength(500, ErrorMessage = "一次最多 500 項")]
    public List<CountLineRequest>? Lines { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // 清單裡的 null 不會被逐項驗證（與損耗相同）：在這裡擋下，否則取欄位時會變成 500
        if (Lines?.Any(l => l is null) == true)
            yield return new ValidationResult("盤點品項不能是空的", [nameof(Lines)]);
        // 有品項沒填 ingredientId 時，框架不會執行這裡（逐項的 [Required] 先失敗），不會誤報重複（測試驗證）
        else if (Lines is not null && Lines.Select(l => l.IngredientId).Distinct().Count() != Lines.Count)
            yield return new ValidationResult("同一項食材不能出現兩次", [nameof(Lines)]);
    }
}

public class CountLineRequest
{
    [Required(ErrorMessage = "請提供 ingredientId")]
    public int? IngredientId { get; set; }

    [Required(ErrorMessage = "請提供 countedQty（盤點數量）")]
    [Range(typeof(decimal), "0", "99999999", ErrorMessage = "盤點數量必須介於 0～99,999,999")]
    [DecimalPlaces(2)]                        // 對應資料庫 decimal(10,2)
    public decimal? CountedQty { get; set; }

    /// <summary>
    /// 實際數到的時間（選填）：先記在紙上、之後才輸入時填寫。系統數量會回推到這個時間
    /// （目前庫存 − 這個時間之後的異動），數完到輸入之間的收貨、出餐、損耗才不會被算成差異。不送＝輸入當下。
    /// 必須寫明時區（例如 +08:00），沒有時區回 400（見 ExplicitOffsetDateTimeConverter）
    /// </summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(ExplicitOffsetDateTimeConverter))]
    public DateTimeOffset? CountedAt { get; set; }
}

/// <summary>退回重盤、取消（需要原因）</summary>
public class InventoryCountReasonRequest
{
    // [Required] 對字串會先去掉空白再檢查，只有空白（"   "）也會被擋下（測試驗證；PR 2-11 突變測試確認不需要另外檢查）
    [Required(ErrorMessage = "請填寫原因")]
    [MaxLength(200, ErrorMessage = "原因最多 200 個字")]
    public string? Reason { get; set; }

    /// <summary>檢視時的版本號（建議帶上）：有帶就比對，避免拿舊畫面退回或取消</summary>
    public byte[]? RowVersion { get; set; }
}

/// <summary>退回重盤：可以只指定要重盤的食材（不送＝全部重盤）</summary>
public class ReturnInventoryCountRequest : InventoryCountReasonRequest
{
    [MinLength(1, ErrorMessage = "要重盤的食材至少一項；全部重盤請不要送 recountIngredientIds")]
    [MaxLength(500, ErrorMessage = "一次最多 500 項")]
    public List<int>? RecountIngredientIds { get; set; }
}

/// <summary>確認盤點：必須帶上檢視時的版本號，確認的必須是看到的數字（與核准叫貨單相同的原則）</summary>
public class ConfirmInventoryCountRequest
{
    [Required(ErrorMessage = "確認時必須提供 rowVersion")]
    public byte[]? RowVersion { get; set; }
}

/// <summary>盤點單的一項</summary>
/// <param name="SystemQty">輸入數量當時的系統庫存；盲盤：只有確認的人（老闆、店長）在送出之後才看得到，其他情況為 null</param>
/// <param name="VarianceQty">差異＝盤點數量 − 系統數量（負數＝短少）；看不到系統數量時為 null</param>
/// <param name="VarianceValue">差異金額＝差異 × 輸入當時的單價</param>
public record InventoryCountLineResponse(
    int IngredientId, string Name, string Unit, decimal? CountedQty, string? CountedBy, DateTime? CountedAt,
    decimal? SystemQty, decimal? VarianceQty, decimal? VarianceValue);

/// <summary>一張盤點單（GET /api/inventory-counts/{id} 與各操作的回應）</summary>
/// <param name="VariancePercent">差異金額（絕對值合計）占系統庫存價值的 %；看不到系統數量時為 null</param>
/// <param name="RequiresOwnerApproval">依目前的系統設定，差異超過門檻，需要老闆確認</param>
public record InventoryCountResponse(
    int Id, int StoreId, string Scope, string Status, string? Note,
    UserStamp Started, UserStamp? Submitted, UserStamp? Confirmed, bool ConfirmedByCounter, string? ReturnOrCancelReason, string? ReturnReason,
    int LineCount, int CountedLineCount, List<InventoryCountLineResponse> Lines,
    decimal? SystemValue, decimal? VarianceValue, decimal? VariancePercent, bool? RequiresOwnerApproval,
    byte[] RowVersion);

/// <summary>盤點單列表的一列（GET /api/inventory-counts）</summary>
public record InventoryCountSummary(
    int Id, int StoreId, string Scope, string Status, UserStamp Started, DateTime? SubmittedAt, DateTime? ConfirmedAt,
    int LineCount, int CountedLineCount);
