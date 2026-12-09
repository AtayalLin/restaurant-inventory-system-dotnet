using System.ComponentModel.DataAnnotations;

namespace InventoryApi.Dtos;

/// <summary>輸入一個期間的費用（PUT /api/expenses）：送出的科目覆蓋原值，沒送的不變；金額 0＝清除</summary>
public class ExpensesRequest : IValidatableObject
{
    /// <summary>門市；老闆不送＝總部費用。店長一律用 Token 的門市</summary>
    public int? StoreId { get; set; }

    [Required(ErrorMessage = "請指定期間的第一天 periodStart（台灣日期）")]
    public DateOnly? PeriodStart { get; set; }

    [Required(ErrorMessage = "請提供費用項目")]
    [MinLength(1, ErrorMessage = "至少要有一項")]
    [MaxLength(20, ErrorMessage = "一次最多 20 項")]
    public List<ExpenseItemRequest>? Items { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Items?.Any(i => i is null) == true)
            yield return new ValidationResult("費用項目不能是空的", [nameof(Items)]);
        else if (Items is not null && Items.Select(i => i.Category).Distinct().Count() != Items.Count)
            yield return new ValidationResult("同一個科目不能出現兩次", [nameof(Items)]);
    }
}

public class ExpenseItemRequest
{
    [Required(ErrorMessage = "請提供 category（費用科目）")]
    [EnumDataType(typeof(Models.ExpenseCategory), ErrorMessage = "不支援的費用科目")]
    public string? Category { get; set; }

    [Required(ErrorMessage = "請提供 amount（金額）")]
    [Range(typeof(decimal), "0", "9999999999", ErrorMessage = "金額必須介於 0～9,999,999,999")]
    [DecimalPlaces(2)]
    public decimal? Amount { get; set; }
}

/// <summary>一個科目的金額（GET /api/expenses）</summary>
public record ExpenseItem(string Category, string Name, string Group, decimal Amount);

public record ExpensesResponse(int? StoreId, DateOnly PeriodStart, DateOnly PeriodEnd, string PeriodName, bool Closed, List<ExpenseItem> Items);

/// <summary>損益表的一行</summary>
/// <param name="Key">科目代碼（sales、foodCost、grossProfit、labor、primeCost、controllable、controllableProfit、occupancy、operatingProfit、fourWallEbitda、depreciation、interest、netProfit）</param>
/// <param name="PercentOfSales">占營業額 %</param>
/// <param name="TargetPercent">目標值（食材、人事、主要成本才有）</param>
/// <param name="OverTarget">超過目標</param>
/// <param name="Details">細項（費用科目）</param>
public record ProfitAndLossLine(string Key, string Name, decimal Amount, decimal? PercentOfSales, decimal? TargetPercent, bool OverTarget,
    List<ExpenseItem>? Details);

/// <summary>
/// 門市損益表（GET /api/reports/profit-and-loss?storeId=&amp;periodStart=，PR 2-13）。
/// 依 USAR 的順序；做到哪一層依餐廳規模（Level：GrossProfit 單店、OperatingProfit 中型、FourWall 大型連鎖）
/// </summary>
/// <param name="FoodCostClosed">食材成本來自已結算的差異報表（數字固定）</param>
public record StoreProfitAndLoss(int StoreId, string StoreName, DateOnly PeriodStart, DateOnly PeriodEnd, string PeriodName,
    string Level, bool FoodCostClosed, List<ProfitAndLossLine> Lines);

/// <summary>公司損益（老闆不指定門市）：各門市的損益加總，再扣總部費用（四牆利潤之後才扣，業界做法）</summary>
public record CompanyProfitAndLoss(DateOnly PeriodStart, DateOnly PeriodEnd, string PeriodName, string Level,
    List<StoreProfitAndLoss> Stores, List<ProfitAndLossLine> Totals, decimal HeadquartersOverhead, decimal CompanyProfit,
    decimal? CompanyProfitPercent);
