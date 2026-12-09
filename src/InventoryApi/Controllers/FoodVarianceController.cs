using InventoryApi.Auth;
using InventoryApi.Dtos;
using InventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace InventoryApi.Controllers;

/// <summary>
/// 實際 vs 理論食材差異與期間結算（PR 2-12，設計文件 3.9）。有金額，限老闆與店長；店長只看自己門市，老闆要指定門市
/// （差異與結算都以門市為單位：各店的期初、期末盤點不同）
/// </summary>
[ApiController]
[Authorize(Roles = Roles.OwnerOrManager)]
public class FoodVarianceController(FoodVarianceService variance, ReportService reports) : ApiControllerBase
{
    // GET /api/reports/food-variance?from=2026-11-01&to=2026-11-30&storeId=1
    [HttpGet("api/reports/food-variance")]
    public async Task<IActionResult> Report([FromQuery] ReportPeriodQuery query)
    {
        var (storeId, error) = await ResolveSingleStoreAsync(query.StoreId);
        return error ?? Ok(await variance.ReportAsync(storeId!.Value, query.From!.Value, query.To!.Value));
    }

    // POST /api/period-closings：結算一個報表期間（結算後差異報表的數字固定）
    [HttpPost("api/period-closings")]
    public async Task<IActionResult> Close(ClosePeriodRequest req)
    {
        var (storeId, error) = await ResolveSingleStoreAsync(req.StoreId);
        if (error is not null) return error;
        return ToActionResult(await variance.CloseAsync(storeId!.Value, req.PeriodStart!.Value, User.GetUserId()), Ok);
    }

    // GET /api/period-closings?storeId=：已結算的期間（新的在前，最多 100 筆）
    [HttpGet("api/period-closings")]
    public async Task<IActionResult> List([FromQuery] int? storeId)
    {
        var (store, error) = await reports.ResolveStoreAsync(User.GetStoreScope(), storeId);
        return error is not null ? Problem(statusCode: 400, title: error) : Ok(await variance.ListClosingsAsync(store));
    }

    /// <summary>店長用 Token 的門市；老闆一定要指定門市</summary>
    private async Task<(int? StoreId, IActionResult? Error)> ResolveSingleStoreAsync(int? requested)
    {
        var (store, error) = await reports.ResolveStoreAsync(User.GetStoreScope(), requested);
        if (error is not null) return (null, Problem(statusCode: 400, title: error));
        return store is null ? (null, Problem(statusCode: 400, title: "差異報表與結算以門市為單位，請指定 storeId")) : (store, null);
    }
}
