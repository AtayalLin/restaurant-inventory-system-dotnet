using InventoryApi.Auth;
using InventoryApi.Data;
using InventoryApi.Dtos;
using InventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace InventoryApi.Controllers;

/// <summary>出餐 API：POST /api/products/{id}/serve。三種角色都可出餐，但只能出自己門市的商品</summary>
[ApiController]
[Route("api/products")]
[Authorize(Roles = Roles.AnyStoreRole)]
public class ServeController(InventoryService inventory, AppDbContext db) : ControllerBase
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
            problem.Extensions["shortages"] = await HideCountedStockAsync(result.Shortages!);
            return UnprocessableEntity(problem);
        }

        if (result.Status == ServeStatus.Conflict)
            return Problem(statusCode: 409, title: "庫存正在被其他人更新，請稍後再試");

        return Ok(new { message = "出餐完成" });
    }

    /// <summary>盲盤（PR 2-11）：盤點中食材的目前庫存不回給盤點的人（員工），否則出一筆很大的量就能問出確切的系統數量</summary>
    /// <remarks>
    /// 已知限制：「庫存不足」這個結果本身仍透露庫存小於需要量，反覆嘗試可以縮小範圍（出餐必須在不足時失敗，無法隱藏）。
    /// 這類嘗試要花很多次失敗的出餐，盤點差異也仍由店長檢視；見設計文件 3.9 的已知限制
    /// </remarks>
    private async Task<List<Shortage>> HideCountedStockAsync(List<Shortage> shortages)
    {
        if (User.CanReviewInventoryCounts()) return shortages;
        var open = await InventoryCountService.OpenCountStatusesAsync(db, shortages.Select(s => s.IngredientId).ToList());
        return shortages.Select(s => open.ContainsKey(s.IngredientId) ? s with { Available = null } : s).ToList();   // 盤點中、待確認都不給數字
    }
}