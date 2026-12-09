using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Models;

/// <summary>
/// 一個報表期間的人事與費用（PR 2-13，設計文件 3.9）：先手動輸入，之後再串接排班與薪資系統。
/// 科目依美國餐飲業統一會計制度（USAR）的損益表順序；StoreId 為 null 是總部費用（只在公司層級扣除）
/// </summary>
public class PeriodExpense
{
    public int Id { get; set; }

    /// <summary>門市；null＝總部（只能記總部費用）</summary>
    public int? StoreId { get; set; }

    /// <summary>報表期間的第一天（台灣日期）</summary>
    public DateOnly PeriodStart { get; set; }

    public ExpenseCategory Category { get; set; }

    [Precision(12, 2)]
    public decimal Amount { get; set; }

    public int UpdatedByUserId { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>費用科目（USAR 的分組見 <see cref="ExpenseCategories"/>）</summary>
public enum ExpenseCategory
{
    Salaries,              // 人事：薪資
    Benefits,              // 人事：勞健保、勞退與其他福利（台灣約為薪資的 18%～25%）
    Utilities,             // 可控費用：水電瓦斯
    Marketing,             // 可控費用：行銷
    Repairs,               // 可控費用：維修保養
    Administrative,        // 可控費用：行政與一般（刷卡手續費、文具、軟體等）
    OtherControllable,     // 可控費用：其他營業費用
    Rent,                  // 佔用成本：租金
    PropertyTaxInsurance,  // 佔用成本：房屋稅、保險
    Depreciation,          // 折舊
    Interest,              // 利息
    HeadquartersOverhead,  // 總部費用（只能記在總部，公司層級才扣除）
}

public static class ExpenseCategories
{
    public static readonly ExpenseCategory[] Labor = [ExpenseCategory.Salaries, ExpenseCategory.Benefits];
    public static readonly ExpenseCategory[] Controllable =
        [ExpenseCategory.Utilities, ExpenseCategory.Marketing, ExpenseCategory.Repairs, ExpenseCategory.Administrative, ExpenseCategory.OtherControllable];
    public static readonly ExpenseCategory[] Occupancy = [ExpenseCategory.Rent, ExpenseCategory.PropertyTaxInsurance];

    public static string Text(ExpenseCategory c) => c switch
    {
        ExpenseCategory.Salaries => "薪資",
        ExpenseCategory.Benefits => "勞健保與福利",
        ExpenseCategory.Utilities => "水電瓦斯",
        ExpenseCategory.Marketing => "行銷",
        ExpenseCategory.Repairs => "維修保養",
        ExpenseCategory.Administrative => "行政與一般",
        ExpenseCategory.OtherControllable => "其他營業費用",
        ExpenseCategory.Rent => "租金",
        ExpenseCategory.PropertyTaxInsurance => "房屋稅與保險",
        ExpenseCategory.Depreciation => "折舊",
        ExpenseCategory.Interest => "利息",
        ExpenseCategory.HeadquartersOverhead => "總部費用",
        _ => c.ToString(),
    };
}
