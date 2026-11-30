using InventoryApi.Auth;
using InventoryApi.Dtos;
using InventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace InventoryApi.Controllers;

/// <summary>
/// 商品與配方管理 API：/api/products（出餐 POST /api/products/{id}/serve 在 ServeController）。
/// </summary>
/// <remarks>
/// 角色檢查分兩層：
/// 1. 這裡的 [Authorize(Roles)]：員工只能查詢，寫入操作直接 403
/// 2. ProductService：依「商品來源」判斷店長能改哪些欄位（總部商品只能調整售價與上下架）
/// 門市範圍一律從 Token 取得（User.GetStoreScope()），不信任前端傳入的值。
/// </remarks>
[ApiController]
[Route("api/products")]
[Authorize]
public class ProductsController(ProductService products) : ControllerBase
{
    // GET /api/products：列出可見的商品與配方（三種角色都可以）
    [HttpGet]
    public async Task<List<ProductResponse>> GetAll() =>
        (await products.GetAllAsync(User.GetStoreScope())).Select(ProductResponse.From).ToList();

    // GET /api/products/1
    [HttpGet("{id:int}")]
    public async Task<ActionResult<ProductResponse>> GetById(int id)
    {
        var product = await products.GetAsync(id, User.GetStoreScope());
        return product is null ? NotFound() : ProductResponse.From(product);
    }

    // POST /api/products：老闆建立總部商品（需指定 storeId）、店長建立店限定商品
    [HttpPost]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public async Task<IActionResult> Create(ProductRequest req)
    {
        var result = await products.CreateAsync(req, User.GetStoreScope());
        return ToActionResult(result, p =>
            CreatedAtAction(nameof(GetById), new { id = p.Id }, ProductResponse.From(p)));
    }

    // PUT /api/products/1：修改名稱與整份配方（需帶 rowVersion；售價請用 store-settings 調整）
    [HttpPut("{id:int}")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public async Task<IActionResult> Update(int id, ProductUpdateRequest req)
    {
        var result = await products.UpdateAsync(id, req, User.GetStoreScope());
        return ToActionResult(result, p => Ok(ProductResponse.From(p)));
    }

    // PATCH /api/products/1/store-settings：門市售價、上下架
    [HttpPatch("{id:int}/store-settings")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public async Task<IActionResult> UpdateStoreSettings(int id, ProductStoreSettingsRequest req)
    {
        var result = await products.UpdateStoreSettingsAsync(id, req, User.GetStoreScope());
        return ToActionResult(result, p => Ok(ProductResponse.From(p)));
    }

    // DELETE /api/products/1：已有出餐紀錄時回 409，請改為下架
    [HttpDelete("{id:int}")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public async Task<IActionResult> Delete(int id)
    {
        var result = await products.DeleteAsync(id, User.GetStoreScope());
        return ToActionResult(result, _ => NoContent());
    }

    /// <summary>把 Service 的結果狀態轉成 HTTP 回應；錯誤一律使用 ProblemDetails 格式</summary>
    private IActionResult ToActionResult(ProductResult result, Func<Models.Product, IActionResult> onSuccess) =>
        result.Status switch
        {
            ProductStatus.Success => onSuccess(result.Product!),
            ProductStatus.NotFound => NotFound(),
            // 用 Problem(403) 而不是 Forbid()：Forbid() 會交給認證機制處理，無法附上原因說明
            ProductStatus.Forbidden => Problem(statusCode: 403, title: result.Error),
            ProductStatus.Invalid => Problem(statusCode: 400, title: result.Error),
            ProductStatus.Conflict => Problem(statusCode: 409, title: result.Error),
            _ => throw new InvalidOperationException($"未處理的狀態：{result.Status}"),
        };
}
