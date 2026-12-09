using InventoryApi.Auth;
using InventoryApi.Dtos;
using InventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace InventoryApi.Controllers;

/// <summary>
/// 費用輸入與損益表（PR 2-13）。限老闆與店長：店長只看、只輸入自己門市；老闆可以看公司損益、輸入總部費用
/// </summary>
[ApiController]
[Authorize(Roles = Roles.OwnerOrManager)]
public class ProfitAndLossController(ProfitAndLossService pnl, ReportService reports) : ApiControllerBase
{
    // GET /api/expenses?periodStart=2026-11-01&storeId=：老闆不指定門市＝總部費用
    [HttpGet("api/expenses")]
    public async Task<IActionResult> GetExpenses([FromQuery] DateOnly? periodStart, [FromQuery] int? storeId)
    {
        if (periodStart is null) return Problem(statusCode: 400, title: "請指定 periodStart（期間的第一天）");
        var (store, error) = await reports.ResolveStoreAsync(User.GetStoreScope(), storeId);
        return error is not null ? Problem(statusCode: 400, title: error) : ToActionResult(await pnl.GetExpensesAsync(store, periodStart.Value), Ok);
    }

    // PUT /api/expenses
    [HttpPut("api/expenses")]
    public async Task<IActionResult> SaveExpenses(ExpensesRequest req)
    {
        var (store, error) = await reports.ResolveStoreAsync(User.GetStoreScope(), req.StoreId);
        if (error is not null) return Problem(statusCode: 400, title: error);
        return ToActionResult(await pnl.SaveExpensesAsync(store, req.PeriodStart!.Value, req.Items!, User.GetUserId()), Ok);
    }

    // GET /api/reports/profit-and-loss?periodStart=&storeId=：指定門市（店長一律自己門市）＝門市損益；老闆不指定＝公司損益
    [HttpGet("api/reports/profit-and-loss")]
    public async Task<IActionResult> Report([FromQuery] DateOnly? periodStart, [FromQuery] int? storeId)
    {
        if (periodStart is null) return Problem(statusCode: 400, title: "請指定 periodStart（期間的第一天）");
        var (store, error) = await reports.ResolveStoreAsync(User.GetStoreScope(), storeId);
        if (error is not null) return Problem(statusCode: 400, title: error);
        return store is int id
            ? ToActionResult(await pnl.StoreAsync(id, periodStart.Value), Ok)
            : ToActionResult(await pnl.CompanyAsync(periodStart.Value), Ok);
    }
}
