using InventoryApi.Auth;
using InventoryApi.Data;
using InventoryApi.Dtos;
using InventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace InventoryApi.Controllers;

/// <summary>
/// 報表期間 API：/api/reporting-periods（PR 2-9）。
/// 依系統設定（自然月或 13 期）列出期間，前端用來選「這個月／這一期」，之後的差異報表與損益表也依這些期間計算。
/// 和營運報表一樣，老闆與店長可以查（權限 reports.operations）。
/// </summary>
[ApiController]
[Route("api/reporting-periods")]
[Authorize(Roles = Roles.OwnerOrManager)]
public class ReportingPeriodsController(AppDbContext db) : ControllerBase
{
    /// <summary>一次最多查 731 天（含頭尾，約兩年：自然月最多 25 個月、13 期最多 27 期）</summary>
    private const int MaxRangeDays = 731;

    // GET /api/reporting-periods?from=2026-01-01&to=2026-12-31：與這段日期重疊的所有期間（台灣日期，含頭尾）
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] DateOnly? from, [FromQuery] DateOnly? to)
    {
        if (from is null || to is null)
            return Problem(statusCode: 400, title: "請提供 from 與 to（台灣日期，例如 2026-01-01）");
        if (to < from)
            return Problem(statusCode: 400, title: "to 不能早於 from");
        if (to.Value.DayNumber - from.Value.DayNumber + 1 > MaxRangeDays)
            return Problem(statusCode: 400, title: "一次最多查詢兩年");
        if (from.Value.Year < ReportingCalendar.MinYear || to.Value.Year > ReportingCalendar.MaxYear)
            return Problem(statusCode: 400, title: $"日期必須在 {ReportingCalendar.MinYear}～{ReportingCalendar.MaxYear} 年之間");

        var settings = await db.GetSystemSettingAsync();
        return Ok(ReportingCalendar.Between(settings, from.Value, to.Value).Select(ReportingPeriodResponse.From).ToList());
    }
}
