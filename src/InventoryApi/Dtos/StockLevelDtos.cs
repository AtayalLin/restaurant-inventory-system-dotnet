using System.ComponentModel.DataAnnotations;
using InventoryApi.Models;
using InventoryApi.Services;

namespace InventoryApi.Dtos;

/// <summary>庫存活動中的一項食材（PR 2-3b）</summary>
public class StockLevelCampaignItemRequest
{
    // 必填欄位都設為可為 null 再加 [Required]：漏送時回 400，而不是悄悄當成 0
    [Required(ErrorMessage = "請指定食材")]
    public int? IngredientId { get; set; }

    [Required(ErrorMessage = "請輸入活動期間的安全庫存")]
    [Range(typeof(decimal), "0", "99999999", ErrorMessage = "安全庫存不可為負數")]
    [DecimalPlaces(2)]
    public decimal? SafetyStock { get; set; }

    [Required(ErrorMessage = "請輸入活動期間的最大庫存量")]
    [Range(typeof(decimal), "0", "99999999", ErrorMessage = "最大庫存量不可為負數")]
    [DecimalPlaces(2)]
    public decimal? MaxStockQty { get; set; }
}

/// <summary>庫存活動的內容（新增與修改共用）：期間以台灣日期計算，兩端都包含在內</summary>
public class StockLevelCampaignContent : IValidatableObject
{
    [Required(ErrorMessage = "請輸入活動名稱"), MaxLength(100)]
    public string Name { get; set; } = "";

    [Required(ErrorMessage = "請輸入開始日期")]
    public DateOnly? StartDate { get; set; }

    [Required(ErrorMessage = "請輸入結束日期")]
    public DateOnly? EndDate { get; set; }

    [Required(ErrorMessage = "請列出活動影響的食材"), MinLength(1, ErrorMessage = "活動至少要包含一項食材")]
    public List<StockLevelCampaignItemRequest> Items { get; set; } = [];

    // 欄位之間的規則（[ApiController] 會自動執行，失敗回 400）；資料庫也有對應的 CHECK 約束
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (StartDate > EndDate)
            yield return new ValidationResult("結束日期不可早於開始日期", [nameof(EndDate)]);

        if (Items.Any(i => i is null))
        {
            yield return new ValidationResult("食材清單中有空白的項目", [nameof(Items)]);
            yield break;
        }
        if (Items.Select(i => i.IngredientId).Distinct().Count() != Items.Count)
            yield return new ValidationResult("同一個活動中，同一項食材只能出現一次", [nameof(Items)]);
        // 活動的目的就是調整備貨量，一定要有最大庫存量；並且不可小於安全庫存
        if (Items.Any(i => i.MaxStockQty <= 0))
            yield return new ValidationResult("活動期間的最大庫存量必須大於 0", [nameof(Items)]);
        if (Items.Any(i => i.MaxStockQty < i.SafetyStock))
            yield return new ValidationResult("最大庫存量不可小於安全庫存", [nameof(Items)]);
    }
}

/// <summary>新增庫存活動（POST /api/stock-level-campaigns）</summary>
public class StockLevelCampaignCreateRequest : StockLevelCampaignContent
{
    // 只有老闆使用（指定門市）；店長送來的值會被忽略，一律以 Token 的門市為準
    public int? StoreId { get; set; }
}

/// <summary>修改庫存活動（PUT /api/stock-level-campaigns/{id}）：內容整份取代，門市不變</summary>
public class StockLevelCampaignUpdateRequest : StockLevelCampaignContent
{
    [Required(ErrorMessage = "修改時必須提供 rowVersion")]
    public byte[]? RowVersion { get; set; }
}

public record StockLevelCampaignItemResponse(int IngredientId, string IngredientName, string Unit,
    decimal SafetyStock, decimal MaxStockQty);

public record StockLevelCampaignResponse(
    int Id, int StoreId, string Name, DateOnly StartDate, DateOnly EndDate,
    List<StockLevelCampaignItemResponse> Items,
    UserStamp Created, UserStamp? Updated,
    byte[] RowVersion)
{
    /// <summary>由 Entity 轉換；呼叫前必須已載入品項的食材與操作者</summary>
    public static StockLevelCampaignResponse From(StockLevelCampaign c) => new(
        c.Id, c.StoreId, c.Name, c.StartDate, c.EndDate,
        c.Items.OrderBy(i => i.IngredientId)
            .Select(i => new StockLevelCampaignItemResponse(i.IngredientId, i.Ingredient?.Name ?? "", i.Ingredient?.Unit ?? "",
                i.SafetyStock, i.MaxStockQty))
            .ToList(),
        new UserStamp(c.CreatedByUserId, c.CreatedBy?.Username ?? "", c.CreatedAt),
        c.UpdatedByUserId is int by && c.UpdatedAt is DateTime at ? new UserStamp(by, c.UpdatedBy?.Username ?? "", at) : null,
        c.RowVersion);
}

/// <summary>修改紀錄（GET /api/stock-level-history）。Old 為 null＝之前沒有；New 為 null＝之後沒有</summary>
public record StockLevelHistoryResponse(
    int Id, int StoreId, int? IngredientId, string IngredientName,
    int? CampaignId, string? CampaignName, DateOnly? CampaignStartDate, DateOnly? CampaignEndDate,
    string Action,
    decimal? OldSafetyStock, decimal? NewSafetyStock, decimal? OldMaxStockQty, decimal? NewMaxStockQty,
    UserStamp ChangedBy)
{
    /// <summary>由 Entity 轉換；呼叫前必須已載入 ChangedBy</summary>
    public static StockLevelHistoryResponse From(StockLevelChangeLog l) => new(
        l.Id, l.StoreId, l.IngredientId, l.IngredientName,
        l.CampaignId, l.CampaignName, l.CampaignStartDate, l.CampaignEndDate,
        l.Action.ToString(),
        l.OldSafetyStock, l.NewSafetyStock, l.OldMaxStockQty, l.NewMaxStockQty,
        new UserStamp(l.ChangedByUserId, l.ChangedBy?.Username ?? "", l.ChangedAt));
}

/// <summary>食材今天有效的庫存標準量：活動期間是活動的值（附上活動名稱），否則是平常值</summary>
public record EffectiveStockLevelResponse(decimal SafetyStock, decimal MaxStockQty, int? CampaignId, string? CampaignName)
{
    public static EffectiveStockLevelResponse From(StockLevelSnapshot s) =>
        new(s.SafetyStock, s.MaxStockQty, s.CampaignId, s.CampaignName);
}
