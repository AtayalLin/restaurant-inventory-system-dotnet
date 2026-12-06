using InventoryApi.Auth;
using InventoryApi.Dtos;
using InventoryApi.Models;
using InventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace InventoryApi.Controllers;

/// <summary>
/// 盤點 API：/api/inventory-counts（PR 2-11，設計文件 3.9 節）。
/// 店長開始（權限 inventoryCounts.manage）；員工與店長輸入數量、送出（inventoryCounts.count）；
/// 老闆與店長確認、退回重盤、取消（inventoryCounts.confirm，屬於檢視差異）。
/// 老闆的開始、輸入、送出跟著「老闆參與日常作業」的設定；確認、退回、取消不受限（超過門檻的單只有老闆能處理）。
/// </summary>
[ApiController]
[Route("api/inventory-counts")]
[Authorize(Roles = Roles.AnyStoreRole)]
public class InventoryCountsController(InventoryCountService counts) : ApiControllerBase
{
    private bool IsOwner => User.IsInRole(Roles.Owner);

    // POST /api/inventory-counts：開始盤點（ingredientIds 不送＝全盤）
    [HttpPost]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public async Task<IActionResult> Start(StartInventoryCountRequest req) =>
        ToActionResult(await counts.StartAsync(req, User.GetStoreScope(), User.GetUserId(), IsOwner, User.CanReviewInventoryCounts()),
            c => CreatedAtAction(nameof(GetById), new { id = c.Id }, c));

    // GET /api/inventory-counts?status=Submitted&take=50：盤點單列表（新的在前）
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] InventoryCountStatus? status, [FromQuery] int take = 50)
    {
        if (take is < 1 or > 200)
            return Problem(statusCode: 400, title: "take 必須介於 1～200");
        // 未定義的狀態（例如 status=99）由 ASP.NET Core 的模型繫結擋下（400「The value '99' is invalid.」），這裡不用再檢查
        return Ok(await counts.ListAsync(User.GetStoreScope(), status, take));
    }

    // GET /api/inventory-counts/1：盤點單（盲盤：只有老闆、店長在送出之後看得到系統數量與差異）
    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id) =>
        await counts.GetAsync(id, User.GetStoreScope(), User.CanReviewInventoryCounts()) is { } count ? Ok(count) : NotFound();

    // PUT /api/inventory-counts/1/lines：輸入盤點數量（可以分好幾次、只送部分品項）
    [HttpPut("{id:int}/lines")]
    public async Task<IActionResult> Count(int id, CountLinesRequest req) =>
        ToActionResult(await counts.CountAsync(id, req, User.GetStoreScope(), User.GetUserId(), IsOwner, User.CanReviewInventoryCounts()), Ok);

    // POST /api/inventory-counts/1/submit：送出（所有品項都盤完才能送出）
    [HttpPost("{id:int}/submit")]
    public async Task<IActionResult> Submit(int id) =>
        ToActionResult(await counts.SubmitAsync(id, User.GetStoreScope(), User.GetUserId(), IsOwner, User.CanReviewInventoryCounts()), Ok);

    // POST /api/inventory-counts/1/return：退回重盤（待確認 → 盤點中）；屬於檢視，與確認同一項權限，老闆不受設定限制
    [HttpPost("{id:int}/return")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public async Task<IActionResult> Return(int id, ReturnInventoryCountRequest req) =>
        ToActionResult(await counts.ReturnAsync(id, req.Reason!, req.RecountIngredientIds, req.RowVersion, User.GetStoreScope(), User.GetUserId()), Ok);

    // POST /api/inventory-counts/1/cancel：取消（不調整庫存）；屬於檢視，與確認同一項權限，老闆不受設定限制
    [HttpPost("{id:int}/cancel")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public async Task<IActionResult> Cancel(int id, InventoryCountReasonRequest req) =>
        ToActionResult(await counts.CancelAsync(id, req.Reason!, req.RowVersion, User.GetStoreScope(), User.GetUserId(), IsOwner), Ok);

    // POST /api/inventory-counts/1/confirm：確認並依差異調整庫存（需帶檢視時的 rowVersion）
    [HttpPost("{id:int}/confirm")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public async Task<IActionResult> Confirm(int id, ConfirmInventoryCountRequest req) =>
        ToActionResult(await counts.ConfirmAsync(id, req.RowVersion!, User.GetStoreScope(), User.GetUserId(), IsOwner), Ok);
}
