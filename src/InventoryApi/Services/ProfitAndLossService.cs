using InventoryApi.Data;
using InventoryApi.Dtos;
using InventoryApi.Models;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Services;

/// <summary>
/// 費用輸入與損益表（PR 2-13，設計文件 3.9 節）。
/// </summary>
/// <remarks>
/// <para>
/// 損益表依美國餐飲業統一會計制度（USAR）的順序：營業額 → 食材成本（實際，取自差異報表）→ 食材毛利 → 人事 → 主要成本
/// → 可控費用 → 可控利潤 → 佔用成本 → 門市營業利益（四牆利潤）→ 折舊、利息 → 淨利。
/// </para>
/// <para>
/// 做到哪一層依規模：單店到主要成本（小店最常看的指標）；中型到門市淨利；大型連鎖的門市停在四牆利潤（不含總部費用），
/// 公司層級加總各店再扣總部費用（四牆 EBITDA 的業界定義）。
/// </para>
/// </remarks>
public class ProfitAndLossService(AppDbContext db, FoodVarianceService variance, TimeProvider clock)
{
    // ==================== 費用 ====================

    public async Task<ServiceResult<ExpensesResponse>> GetExpensesAsync(int? storeId, DateOnly periodStart)
    {
        var settings = await db.GetSystemSettingAsync();
        var period = ReportingCalendar.Containing(settings, periodStart);
        if (period.Start != periodStart)
            return ServiceResult<ExpensesResponse>.Fail(ResultStatus.Invalid, $"periodStart 必須是報表期間的第一天（{period.Name} 從 {period.Start:yyyy-MM-dd} 開始）");
        var saved = await db.PeriodExpenses.AsNoTracking()
            .Where(e => e.StoreId == storeId && e.PeriodStart == periodStart).ToDictionaryAsync(e => e.Category, e => e.Amount);
        var categories = storeId is null ? [ExpenseCategory.HeadquartersOverhead] : Enum.GetValues<ExpenseCategory>().Where(c => c != ExpenseCategory.HeadquartersOverhead);
        var closed = storeId is int id && await db.PeriodClosings.AnyAsync(c => c.StoreId == id && c.PeriodStart == periodStart);
        return ServiceResult<ExpensesResponse>.Ok(new ExpensesResponse(storeId, period.Start, period.End, period.Name, closed,
            categories.Select(c => new ExpenseItem(c.ToString(), ExpenseCategories.Text(c), Group(c), saved.GetValueOrDefault(c))).ToList()));
    }

    /// <summary>輸入費用：送出的科目覆蓋原值（金額 0＝清除）。已結算的期間不能改（數字已經給老闆看過）</summary>
    public async Task<ServiceResult<ExpensesResponse>> SaveExpensesAsync(int? storeId, DateOnly periodStart, List<ExpenseItemRequest> items, int userId)
    {
        var current = await GetExpensesAsync(storeId, periodStart);
        if (current.Status != ResultStatus.Success) return current;
        if (current.Value!.Closed)
            return ServiceResult<ExpensesResponse>.Fail(ResultStatus.Conflict, $"{current.Value.PeriodName} 已經結算，費用不能再修改");
        var categories = items.Select(i => Enum.Parse<ExpenseCategory>(i.Category!)).ToList();
        if (storeId is null && categories.Any(c => c != ExpenseCategory.HeadquartersOverhead))
            return ServiceResult<ExpensesResponse>.Fail(ResultStatus.Invalid, "總部只能記「總部費用」；門市的費用請指定 storeId");
        if (storeId is not null && categories.Contains(ExpenseCategory.HeadquartersOverhead))
            return ServiceResult<ExpensesResponse>.Fail(ResultStatus.Invalid, "總部費用不能記在門市（四牆利潤不含總部費用）");

        var existing = await db.PeriodExpenses.Where(e => e.StoreId == storeId && e.PeriodStart == periodStart).ToListAsync();
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var item in items)
        {
            var category = Enum.Parse<ExpenseCategory>(item.Category!);
            var row = existing.SingleOrDefault(e => e.Category == category);
            if (item.Amount == 0)
            {
                if (row is not null) db.PeriodExpenses.Remove(row);
                continue;
            }
            if (row is null)
                db.PeriodExpenses.Add(row = new PeriodExpense { StoreId = storeId, PeriodStart = periodStart, Category = category });
            row.Amount = item.Amount!.Value;
            row.UpdatedByUserId = userId;
            row.UpdatedAt = now;
        }
        await db.SaveChangesAsync();
        return await GetExpensesAsync(storeId, periodStart);
    }

    // ==================== 損益表 ====================

    public async Task<ServiceResult<StoreProfitAndLoss>> StoreAsync(int storeId, DateOnly periodStart)
    {
        var settings = await db.GetSystemSettingAsync();
        var period = ReportingCalendar.Containing(settings, periodStart);
        if (period.Start != periodStart)
            return ServiceResult<StoreProfitAndLoss>.Fail(ResultStatus.Invalid, $"periodStart 必須是報表期間的第一天（{period.Name} 從 {period.Start:yyyy-MM-dd} 開始）");
        return ServiceResult<StoreProfitAndLoss>.Ok(await BuildStoreAsync(storeId, period, settings));
    }

    public async Task<ServiceResult<CompanyProfitAndLoss>> CompanyAsync(DateOnly periodStart)
    {
        var settings = await db.GetSystemSettingAsync();
        var period = ReportingCalendar.Containing(settings, periodStart);
        if (period.Start != periodStart)
            return ServiceResult<CompanyProfitAndLoss>.Fail(ResultStatus.Invalid, $"periodStart 必須是報表期間的第一天（{period.Name} 從 {period.Start:yyyy-MM-dd} 開始）");
        var stores = new List<StoreProfitAndLoss>();
        foreach (var storeId in await db.Stores.OrderBy(s => s.Id).Select(s => s.Id).ToListAsync())
            stores.Add(await BuildStoreAsync(storeId, period, settings));

        // 各店同一行相加（每家店的層級相同，行的順序一致）
        var totals = stores.SelectMany(s => s.Lines).GroupBy(l => l.Key)
            .Select(g =>
            {
                var first = g.First();
                return first with { Amount = g.Sum(l => l.Amount), PercentOfSales = null, OverTarget = false, Details = null };
            }).ToList();
        var sales = totals.FirstOrDefault(l => l.Key == "sales")?.Amount ?? 0;
        totals = totals.Select(l => l with
        {
            PercentOfSales = Percent(l.Amount, sales),
            OverTarget = l.TargetPercent is { } target && Percent(l.Amount, sales) is { } p && p > target,
        }).ToList();
        var hq = await db.PeriodExpenses.Where(e => e.StoreId == null && e.PeriodStart == period.Start).SumAsync(e => (decimal?)e.Amount) ?? 0;
        var bottom = totals.LastOrDefault(l => l.Key is "fourWallEbitda" or "netProfit" or "operatingProfit" or "primeCost" or "grossProfit");
        // 單店的最後一行是主要成本（成本，不是利潤）：公司利潤用食材毛利扣人事
        var storeProfit = bottom?.Key switch
        {
            "primeCost" => sales - bottom.Amount,
            null => 0,
            _ => bottom.Amount,
        };
        var company = storeProfit - hq;
        return ServiceResult<CompanyProfitAndLoss>.Ok(new CompanyProfitAndLoss(period.Start, period.End, period.Name, Level(settings),
            stores, totals, hq, company, Percent(company, sales)));
    }

    private async Task<StoreProfitAndLoss> BuildStoreAsync(int storeId, ReportingPeriod period, SystemSetting settings)
    {
        var storeName = await db.Stores.Where(s => s.Id == storeId).Select(s => s.Name).SingleAsync();
        var food = await variance.ReportAsync(storeId, period.Start, period.End);
        var expenses = await db.PeriodExpenses.AsNoTracking()
            .Where(e => e.StoreId == storeId && e.PeriodStart == period.Start).ToDictionaryAsync(e => e.Category, e => e.Amount);
        decimal Sum(IEnumerable<ExpenseCategory> cs) => cs.Sum(c => expenses.GetValueOrDefault(c));
        List<ExpenseItem> Details(IEnumerable<ExpenseCategory> cs) =>
            cs.Select(c => new ExpenseItem(c.ToString(), ExpenseCategories.Text(c), Group(c), expenses.GetValueOrDefault(c))).ToList();

        var sales = food.Sales;
        var foodCost = food.ActualCost;
        var labor = Sum(ExpenseCategories.Labor);
        var controllable = Sum(ExpenseCategories.Controllable);
        var occupancy = Sum(ExpenseCategories.Occupancy);
        var gross = sales - foodCost;
        var controllableProfit = gross - labor - controllable;
        var operating = controllableProfit - occupancy;
        var depreciation = expenses.GetValueOrDefault(ExpenseCategory.Depreciation);
        var interest = expenses.GetValueOrDefault(ExpenseCategory.Interest);

        ProfitAndLossLine Line(string key, string name, decimal amount, decimal? target = null, List<ExpenseItem>? details = null)
        {
            var percent = Percent(amount, sales);
            return new ProfitAndLossLine(key, name, amount, percent, target, target is { } t && percent is { } p && p > t, details);
        }
        var lines = new List<ProfitAndLossLine>
        {
            Line("sales", "營業額", sales),
            Line("foodCost", "食材成本（實際）", foodCost, settings.TargetFoodCostPercent),
            Line("grossProfit", "食材毛利", gross),
        };
        var level = Level(settings);
        // 單店：沒有輸入人事時停在食材毛利；有輸入時加上主要成本（設計文件 3.9）
        if (level != "GrossProfit" || labor > 0)
        {
            lines.Add(Line("labor", "人事成本", labor, settings.TargetLaborCostPercent, Details(ExpenseCategories.Labor)));
            lines.Add(Line("primeCost", "主要成本（食材＋人事）", foodCost + labor, settings.TargetFoodCostPercent + settings.TargetLaborCostPercent));
        }
        if (level is "OperatingProfit" or "FourWall")
        {
            lines.Add(Line("controllable", "可控費用", controllable, details: Details(ExpenseCategories.Controllable)));
            lines.Add(Line("controllableProfit", "可控利潤", controllableProfit));
            lines.Add(Line("occupancy", "佔用成本", occupancy, details: Details(ExpenseCategories.Occupancy)));
        }
        if (level == "OperatingProfit")
        {
            lines.Add(Line("operatingProfit", "門市營業利益", operating));
            lines.Add(Line("depreciation", "折舊", depreciation));
            lines.Add(Line("interest", "利息", interest));
            lines.Add(Line("netProfit", "門市淨利", operating - depreciation - interest));
        }
        if (level == "FourWall")
            lines.Add(Line("fourWallEbitda", "四牆利潤（不含總部費用、折舊、利息）", operating));
        return new StoreProfitAndLoss(storeId, storeName, period.Start, period.End, period.Name, level, food.Closed is not null, lines);
    }

    /// <summary>損益做到哪一層（設計文件 3.9）</summary>
    private static string Level(SystemSetting settings) => settings.Scale switch
    {
        RestaurantScale.SingleStore => "GrossProfit",
        RestaurantScale.MultiStore => "OperatingProfit",
        _ => "FourWall",
    };

    private static string Group(ExpenseCategory c) =>
        ExpenseCategories.Labor.Contains(c) ? "人事"
        : ExpenseCategories.Controllable.Contains(c) ? "可控費用"
        : ExpenseCategories.Occupancy.Contains(c) ? "佔用成本"
        : c == ExpenseCategory.HeadquartersOverhead ? "總部" : "非營業";

    private static decimal? Percent(decimal part, decimal whole) =>
        whole == 0 ? null : decimal.Round(part / whole * 100, 1, MidpointRounding.AwayFromZero);
}
