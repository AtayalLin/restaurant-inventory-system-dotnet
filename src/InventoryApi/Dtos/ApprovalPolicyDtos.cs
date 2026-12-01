using System.ComponentModel.DataAnnotations;
using InventoryApi.Models;

namespace InventoryApi.Dtos;

/// <summary>
/// 核准規則的內容（修改時使用；新增時另外加上門市清單）。
/// 起訖日期都不填＝平常規則；都填＝活動規則（台灣日期，含當天）
/// </summary>
public class ApprovalPolicyContent : IValidatableObject
{
    [MaxLength(100)]
    public string? Name { get; set; }

    // 必填：設為可為 null 再加 [Required]，漏送時回 400，而不是悄悄當成 0（金額上限 0＝所有單都要老闆核准）
    [Required(ErrorMessage = "請輸入單張金額上限")]
    [Range(typeof(decimal), "0", "9999999999", ErrorMessage = "單張金額上限不可為負數")]
    [DecimalPlaces(2)]
    public decimal? MaxOrderAmount { get; set; }

    [Range(typeof(decimal), "0", "9999999999", ErrorMessage = "每週累計上限不可為負數")]
    [DecimalPlaces(2)]
    public decimal? MaxWeeklyAmount { get; set; }

    // 可為 null：新增時沒填＝0%（不允許超收）；修改時必填（見 ApprovalPolicyUpdateRequest），避免漏送時悄悄改成 0%
    [Range(typeof(decimal), "0", "100", ErrorMessage = "超收容差必須介於 0～100%")]
    [DecimalPlaces(2)]
    public decimal? OverReceiptTolerancePercent { get; set; }

    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }

    // 欄位之間的規則（[ApiController] 會自動執行，失敗回 400）；資料庫也有對應的 CHECK 約束
    public virtual IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (StartDate.HasValue != EndDate.HasValue)
            yield return new ValidationResult("活動規則的開始與結束日期必須同時填寫；兩者都不填則為平常規則",
                [nameof(StartDate), nameof(EndDate)]);
        else if (StartDate > EndDate)
            yield return new ValidationResult("結束日期不可早於開始日期", [nameof(EndDate)]);

        // 每週上限比單張上限還小的話，單張上限就沒有意義了，通常是輸入錯誤
        if (MaxWeeklyAmount < MaxOrderAmount)
            yield return new ValidationResult("每週累計上限不可小於單張金額上限", [nameof(MaxWeeklyAmount)]);
    }

    /// <summary>
    /// 把內容寫進規則（新增與修改共用；不會修改門市）。
    /// 修改是「整份取代」：每週上限、名稱、起訖日期沒送就是「不設定」（例如拿掉每週上限、改回平常規則）
    /// </summary>
    public void ApplyTo(StoreApprovalPolicy policy)
    {
        policy.Name = string.IsNullOrWhiteSpace(Name) ? null : Name.Trim();
        policy.MaxOrderAmount = MaxOrderAmount!.Value;   // [Required] 已保證有值
        policy.MaxWeeklyAmount = MaxWeeklyAmount;
        policy.OverReceiptTolerancePercent = OverReceiptTolerancePercent ?? 0;
        policy.StartDate = StartDate;
        policy.EndDate = EndDate;
    }
}

/// <summary>新增核准規則（POST /api/approval-policies）：可以一次套用到多家門市，每家門市各存一筆</summary>
public class ApprovalPolicyCreateRequest : ApprovalPolicyContent
{
    [MinLength(1, ErrorMessage = "請至少選擇一家門市")]
    public List<int> StoreIds { get; set; } = [];

    public override IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var result in base.Validate(validationContext))
            yield return result;
        if (StoreIds.Distinct().Count() != StoreIds.Count)
            yield return new ValidationResult("門市清單中有重複的門市", [nameof(StoreIds)]);
    }
}

/// <summary>修改核准規則（PUT /api/approval-policies/{id}）：整份取代內容，需帶 rowVersion；門市不能修改</summary>
public class ApprovalPolicyUpdateRequest : ApprovalPolicyContent
{
    [Required(ErrorMessage = "修改時必須提供 rowVersion")]
    public byte[]? RowVersion { get; set; }

    public override IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var result in base.Validate(validationContext))
            yield return result;
        // 整份取代：超收容差有預設值（0%），漏送的話會悄悄蓋掉原本的設定，所以修改時必須明確送出
        if (OverReceiptTolerancePercent is null)
            yield return new ValidationResult("修改時必須提供 overReceiptTolerancePercent", [nameof(OverReceiptTolerancePercent)]);
    }
}

/// <summary>核准規則的 API 回應</summary>
public record ApprovalPolicyResponse(
    int Id, int StoreId, string? Name, decimal MaxOrderAmount, decimal? MaxWeeklyAmount,
    decimal OverReceiptTolerancePercent, DateOnly? StartDate, DateOnly? EndDate, byte[] RowVersion)
{
    public static ApprovalPolicyResponse From(StoreApprovalPolicy p) => new(
        p.Id, p.StoreId, p.Name, p.MaxOrderAmount, p.MaxWeeklyAmount, p.OverReceiptTolerancePercent,
        p.StartDate, p.EndDate, p.RowVersion);
}

/// <summary>系統設定（GET、PUT /api/settings）</summary>
public record SettingsResponse(bool OwnerCanCreatePurchaseOrders);

/// <summary>修改系統設定：每個設定都必須明確送出，避免漏送時被當成 false 而悄悄關閉功能</summary>
public class SettingsRequest
{
    [Required(ErrorMessage = "請提供 ownerCanCreatePurchaseOrders")]
    public bool? OwnerCanCreatePurchaseOrders { get; set; }
}
