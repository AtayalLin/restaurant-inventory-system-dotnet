using InventoryApi.Auth;
using InventoryApi.Dtos;
using InventoryApi.Models;
using InventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace InventoryApi.Controllers;

/// <summary>
/// 叫貨單 API：/api/purchase-orders（PR 2-2、2-3）。
/// </summary>
/// <remarks>
/// 角色分工（設計文件第 2 節、3.7 節）：
/// - 建立、修改：店長（自己門市）；老闆在系統設定允許時（預設允許）也可以，並且直接核准
/// - 核准：店長只能核准規則內的單（核准層級 Manager），老闆可以核准所有的單
/// - 取消：老闆、店長
/// - 查詢：三種角色都可以（員工現場驗收需要知道叫了什麼），員工看不到單價、金額與核准理由
/// 員工的限制由 [Authorize(Roles)] 負責；老闆能否建單、店長能否核准某張單是業務規則，由 Service 判斷。
/// 門市範圍一律從 Token 取得；操作者（誰建立、誰核准）也從 Token 取得。
/// </remarks>
[ApiController]
[Route("api/purchase-orders")]
[Authorize]
public class PurchaseOrdersController(PurchaseOrderService orders, StockLevelService stockLevels, GoodsReceiptService receipts,
    ILogger<PurchaseOrdersController> logger) : ApiControllerBase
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

    // POST /api/purchase-orders：建立叫貨單（店長；老闆在系統設定允許時也可以，需指定門市）
    [HttpPost]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public async Task<IActionResult> Create(PurchaseOrderRequest req)
    {
        // 店長：一律使用 Token 的門市，忽略請求中的 storeId（防止偽造）；老闆：管理多家門市，必須指定（Service 檢查）
        var storeId = User.GetStoreScope() ?? req.StoreId;
        var result = await orders.CreateAsync(req, storeId, User.GetUserId(), IsOwner);
        return await ToActionResultAsync(result, async o =>
            CreatedAtAction(nameof(GetById), new { id = o.Id }, await ToResponseWithStockWarningsAsync(o)));
    }

    // PUT /api/purchase-orders/1：修改叫貨單（需帶 rowVersion；老闆修改後直接核准）
    [HttpPut("{id:int}")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public async Task<IActionResult> Update(int id, PurchaseOrderUpdateRequest req)
    {
        var result = await orders.UpdateAsync(id, req, User.GetStoreScope(), User.GetUserId(), IsOwner);
        return await ToActionResultAsync(result, async o => Ok(await ToResponseWithStockWarningsAsync(o)));
    }

    // POST /api/purchase-orders/1/approve：核准（需帶 rowVersion；店長只能核准規則內的單）
    [HttpPost("{id:int}/approve")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public async Task<IActionResult> Approve(int id, ApprovePurchaseOrderRequest req)
    {
        var result = await orders.ApproveAsync(id, req.RowVersion!, User.GetStoreScope(), User.GetUserId(), IsOwner);
        return ToActionResult(result, o => Ok(ToResponse(o)));
    }

    private bool IsOwner => User.IsInRole(Roles.Owner);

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

    // POST /api/purchase-orders/1/close：短收結案（老闆、店長；必須填原因）
    [HttpPost("{id:int}/close")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public async Task<IActionResult> Close(int id, ClosePurchaseOrderRequest req)
    {
        var result = await orders.CloseAsync(id, req.Reason, User.GetStoreScope(), User.GetUserId());
        return ToActionResult(result, o => Ok(ToResponse(o)));
    }

    // POST /api/purchase-orders/1/receipts：收貨入庫（員工、店長；老闆在系統設定開啟時也可以），需帶 rowVersion
    // 員工負責現場驗收（設計文件第 2 節），所以三種角色都能呼叫；老闆的限制屬於業務規則，在 Service 判斷
    [HttpPost("{id:int}/receipts")]
    [Authorize(Roles = Roles.AnyStoreRole)]
    public async Task<IActionResult> Receive(int id, GoodsReceiptRequest req)
    {
        var result = await receipts.ReceiveAsync(id, req, User.GetStoreScope(), User.GetUserId(), IsOwner);
        // Location 指向這張叫貨單的收貨紀錄（收貨單沒有單獨的查詢端點）
        return ToActionResult(result, r => CreatedAtAction(nameof(GetReceipts), new { id }, r));
    }

    // GET /api/purchase-orders/1/receipts：這張單的收貨紀錄（收貨單不含金額，員工也看得到）
    [HttpGet("{id:int}/receipts")]
    public async Task<IActionResult> GetReceipts(int id) =>
        await receipts.GetReceiptsAsync(id, User.GetStoreScope()) is { } list ? Ok(list) : NotFound();

    private PurchaseOrderResponse ToResponse(PurchaseOrder order) => PurchaseOrderResponse.From(order, User.CanSeeCosts());

    /// <summary>
    /// 建立與修改時，另外附上「叫貨後超過最大庫存量」的提醒（只提醒、不阻擋，PR 2-3b）。
    /// 這個提醒要查其他未到貨的單，所以只在送出的當下計算，列表與查詢不重算
    /// </summary>
    /// <remarks>
    /// 執行到這裡時叫貨單已經寫入成功。提醒只是輔助資訊，查詢失敗（例如逾時）時不能回 500：
    /// 前端會以為建單失敗而重送，產生重複的單。所以失敗時記錄下來，照樣回傳成功、只是少了這個提醒
    /// </remarks>
    private async Task<PurchaseOrderResponse> ToResponseWithStockWarningsAsync(PurchaseOrder order)
    {
        List<string> warnings;
        try
        {
            warnings = await stockLevels.OverMaxStockWarningsAsync(order);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "叫貨單 {OrderId} 已寫入，但計算最大庫存量提醒時失敗，回應不附提醒", order.Id);
            warnings = [];
        }
        return PurchaseOrderResponse.From(order, User.CanSeeCosts(), warnings);
    }
}
