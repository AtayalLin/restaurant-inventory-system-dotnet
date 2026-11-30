using InventoryApi.Auth;
using InventoryApi.Dtos;
using InventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace InventoryApi.Controllers;

/// <summary>出餐 API：POST /api/products/{id}/serve。三種角色都可出餐，但只能出自己門市的商品</summary>
[ApiController]
[Route("api/products")]
[Authorize(Roles = Roles.Owner + "," + Roles.Manager + "," + Roles.Staff)]
public class ServeController(InventoryService inventory) : ControllerBase
{
    [HttpPost("{id:int}/serve")]
    public async Task<IActionResult> Serve(int id, ServeRequest req)
    {
        // 門市範圍從 Token 取得；別家門市或已下架的商品會得到 ProductNotFound → 404
        var result = await inventory.ServeAsync(id, req.Quantity, User.GetStoreScope());

        if (result.Status == ServeStatus.ProductNotFound)
            return NotFound();

        if (result.Status == ServeStatus.InsufficientStock)
        {
            // 422：請求格式正確，但業務規則不允許；附上所有不足項目給前端顯示
            var problem = new ProblemDetails { Status = 422, Title = "食材庫存不足" };
            problem.Extensions["shortages"] = result.Shortages;
            return UnprocessableEntity(problem);
        }

        if (result.Status == ServeStatus.Conflict)
            return Problem(statusCode: 409, title: "庫存正在被其他人更新，請稍後再試");

        return Ok(new { message = "出餐完成" });
    }
}