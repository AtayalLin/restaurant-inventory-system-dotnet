using InventoryApi.Auth;
using InventoryApi.Dtos;
using InventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace InventoryApi.Controllers;

/// <summary>
/// 庫存標準量的修改紀錄：/api/stock-level-history（PR 2-3b）。
/// 標準量交給門市維護，老闆要查得到「誰、什麼時候、把哪一項改成多少」才放心授權。
/// 老闆看全部門市，店長看自己門市；員工看不到。
/// </summary>
[ApiController]
[Route("api/stock-level-history")]
[Authorize(Roles = Roles.OwnerOrManager)]
public class StockLevelHistoryController(StockLevelService stockLevels) : ControllerBase
{
    private const int MaxTake = 200;

    // GET /api/stock-level-history?ingredientId=1&take=50：新的在前，預設 50 筆、最多 200 筆
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] int? ingredientId, [FromQuery] int take = 50)
    {
        if (take is < 1 or > MaxTake)
            return Problem(statusCode: 400, title: $"take 必須介於 1～{MaxTake}");

        var logs = await stockLevels.GetHistoryAsync(User.GetStoreScope(), ingredientId, take);
        return Ok(logs.Select(StockLevelHistoryResponse.From));
    }
}
