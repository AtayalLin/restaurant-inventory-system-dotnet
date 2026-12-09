using InventoryApi.Auth;
using InventoryApi.Dtos;
using InventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace InventoryApi.Controllers;

/// <summary>
/// 損耗登記 API：/api/waste（PR 2-10）。
/// 員工、店長都可以登記（損耗在現場發生）；老闆跟著系統設定「老闆參與日常作業」（權限 waste.log）。
/// 員工看得到自己門市的損耗紀錄，但看不到金額。
/// </summary>
[ApiController]
[Route("api/waste")]
[Authorize(Roles = Roles.AnyStoreRole)]   // 白名單：之後新增的角色預設不能登記或查看損耗
public class WasteController(WasteService waste, ReportService reports) : ApiControllerBase
{
    // POST /api/waste：登記損耗（一次可以多項，全部成功或全部不扣）
    [HttpPost]
    public async Task<IActionResult> Log(WasteRequest req)
    {
        var result = await waste.LogAsync(req, User.GetStoreScope(), User.GetUserId(), User.IsInRole(Roles.Owner), User.CanSeeCosts(),
            User.CanReviewInventoryCounts());
        return ToActionResult(result, entries => StatusCode(201, entries));
    }

    // GET /api/waste?from=2026-12-01&to=2026-12-31&storeId=：期間內的損耗紀錄（新的在前，最多 500 筆，超過時 truncated = true）
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] ReportPeriodQuery query)
    {
        var (storeId, error) = await reports.ResolveStoreAsync(User.GetStoreScope(), query.StoreId);
        if (error is not null)
            return Problem(statusCode: 400, title: error);
        return Ok(await waste.ListAsync(storeId, query.From!.Value, query.To!.Value, User.CanSeeCosts()));
    }
}
