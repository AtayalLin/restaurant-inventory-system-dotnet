using InventoryApi.Auth;
using InventoryApi.Dtos;
using InventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace InventoryApi.Controllers;

/// <summary>
/// 庫存活動 API：/api/stock-level-campaigns（PR 2-3b，設計文件 3.6）。
/// 店長為年節、尾牙等期間調整多項食材的安全庫存與最大庫存量，到期自動回到平常值。
/// 老闆與店長都可以管理（店長只限自己門市，他店的活動回 404）；員工不能管理。
/// </summary>
[ApiController]
[Route("api/stock-level-campaigns")]
[Authorize(Roles = Roles.OwnerOrManager)]
public class StockLevelCampaignsController(StockLevelService stockLevels) : ApiControllerBase
{
    private const int MaxTake = 200;

    // GET /api/stock-level-campaigns?storeId=&includeEnded=false&take=50：老闆看全部（可用 storeId 指定門市），
    // 店長看自己門市（storeId 無作用）；預設只列出還沒結束的活動，預設 50 筆、最多 200 筆
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] int? storeId, [FromQuery] bool includeEnded = false,
        [FromQuery] int take = 50)
    {
        if (take is < 1 or > MaxTake)
            return Problem(statusCode: 400, title: $"take 必須介於 1～{MaxTake}");

        var campaigns = await stockLevels.GetCampaignsAsync(User.GetStoreScope(), storeId, includeEnded, take);
        return Ok(campaigns.Select(StockLevelCampaignResponse.From));
    }

    // GET /api/stock-level-campaigns/1
    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id) =>
        await stockLevels.GetCampaignAsync(id, User.GetStoreScope()) is { } campaign
            ? Ok(StockLevelCampaignResponse.From(campaign))
            : NotFound();

    // POST /api/stock-level-campaigns：店長一律使用 Token 的門市；老闆必須指定門市
    [HttpPost]
    public async Task<IActionResult> Create(StockLevelCampaignCreateRequest req)
    {
        var result = await stockLevels.CreateCampaignAsync(req, User.GetStoreScope() ?? req.StoreId, User.GetUserId());
        return ToActionResult(result, c =>
            CreatedAtAction(nameof(GetById), new { id = c.Id }, StockLevelCampaignResponse.From(c)));
    }

    // PUT /api/stock-level-campaigns/1：整份取代（需帶 rowVersion）
    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, StockLevelCampaignUpdateRequest req)
    {
        var result = await stockLevels.UpdateCampaignAsync(id, req, User.GetStoreScope(), User.GetUserId());
        return ToActionResult(result, c => Ok(StockLevelCampaignResponse.From(c)));
    }

    // DELETE /api/stock-level-campaigns/1：版本號以 If-Match 標頭帶入（格式規則見 ApiControllerBase.TryParseIfMatch）
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, [FromHeader(Name = "If-Match")] string? ifMatch)
    {
        if (TryParseIfMatch(ifMatch, out var rowVersion) is { } invalid)
            return invalid;

        var result = await stockLevels.DeleteCampaignAsync(id, rowVersion, User.GetStoreScope(), User.GetUserId());
        return ToActionResult(result, _ => NoContent());
    }
}
