using InventoryApi.Auth;
using InventoryApi.Dtos;
using InventoryApi.Models;
using InventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace InventoryApi.Controllers;

/// <summary>
/// 叫貨單 API：/api/purchase-orders（PR 2-2）。
/// </summary>
/// <remarks>
/// 角色分工（設計文件第 2 節）：
/// - 建立、修改：店長（自己門市）。老闆是總部，只定規則與核准，不參與日常採購
/// - 核准：這個 PR 只有老闆；PR 2-3 加入「店長在核准規則內自行核准」
/// - 取消：老闆、店長
/// - 查詢：三種角色都可以（員工現場驗收需要知道叫了什麼），員工看不到單價與金額
/// 門市範圍一律從 Token 取得；操作者（誰建立、誰核准）也從 Token 取得。
/// </remarks>
[ApiController]
[Route("api/purchase-orders")]
[Authorize]
public class PurchaseOrdersController(PurchaseOrderService orders) : ApiControllerBase
{
    // GET /api/purchase-orders?status=Pending&take=50：最新的單在前，最多 take 筆
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] PurchaseOrderStatus? status, [FromQuery] int take = 50)
    {
        // 文字以外的數字（例如 status=99）也能綁定成列舉，這裡擋下未定義的值
        if (status is { } s && !Enum.IsDefined(s))
            return Problem(statusCode: 400, title: "不支援的狀態");
        // 筆數上限：單據會隨營運時間不斷累積，不限筆數的話回應會越來越慢（完整分頁留到階段 3 的前端）
        if (take is < 1 or > 200)
            return Problem(statusCode: 400, title: "take 必須介於 1～200");

        var list = await orders.GetAllAsync(User.GetStoreScope(), status, take);
        return Ok(list.Select(ToResponse));
    }

    // GET /api/purchase-orders/1
    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id) =>
        await orders.GetAsync(id, User.GetStoreScope()) is { } order ? Ok(ToResponse(order)) : NotFound();

    // POST /api/purchase-orders：建立叫貨單（店長）
    [HttpPost]
    [Authorize(Roles = Roles.Manager)]
    public async Task<IActionResult> Create(PurchaseOrderRequest req)
    {
        // 店長一定屬於某家門市（資料庫 CHECK 約束與 GetStoreScope 都保證這點）
        var result = await orders.CreateAsync(req, User.GetStoreScope()!.Value, User.GetUserId());
        return ToActionResult(result, o => CreatedAtAction(nameof(GetById), new { id = o.Id }, ToResponse(o)));
    }

    // PUT /api/purchase-orders/1：修改叫貨單（店長；需帶 rowVersion）
    [HttpPut("{id:int}")]
    [Authorize(Roles = Roles.Manager)]
    public async Task<IActionResult> Update(int id, PurchaseOrderUpdateRequest req)
    {
        var result = await orders.UpdateAsync(id, req, User.GetStoreScope()!.Value, User.GetUserId());
        return ToActionResult(result, o => Ok(ToResponse(o)));
    }

    // POST /api/purchase-orders/1/approve：核准（這個 PR 只有老闆；需帶 rowVersion）
    [HttpPost("{id:int}/approve")]
    [Authorize(Roles = Roles.Owner)]
    public async Task<IActionResult> Approve(int id, ApprovePurchaseOrderRequest req)
    {
        var result = await orders.ApproveAsync(id, req.RowVersion!, User.GetStoreScope(), User.GetUserId());
        return ToActionResult(result, o => Ok(ToResponse(o)));
    }

    // POST /api/purchase-orders/1/cancel：取消（老闆、店長）
    // 取消原因是選填，允許完全不帶 body：專案開啟了 Nullable，非 null 的參數預設會要求 body 不可為空，
    // 前端只送 POST、不帶內容時會被擋成 400
    [HttpPost("{id:int}/cancel")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public async Task<IActionResult> Cancel(int id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] CancelPurchaseOrderRequest? req)
    {
        var result = await orders.CancelAsync(id, req?.Reason, User.GetStoreScope(), User.GetUserId());
        return ToActionResult(result, o => Ok(ToResponse(o)));
    }

    private PurchaseOrderResponse ToResponse(PurchaseOrder order) => PurchaseOrderResponse.From(order, User.CanSeeCosts());
}
