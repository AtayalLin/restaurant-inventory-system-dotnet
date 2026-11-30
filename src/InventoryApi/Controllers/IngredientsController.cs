using InventoryApi.Auth;
using InventoryApi.Data;
using InventoryApi.Dtos;
using InventoryApi.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Controllers;

/// <summary>
/// 食材 CRUD API，路由為 /api/ingredients。
/// 權限：所有登入者可查詢自己門市的食材；新增、修改、刪除限老闆與店長。
/// 跨門市存取一律回 404（而非 403），不讓其他門市的人得知該筆資料是否存在。
/// </summary>
[ApiController]                   // 自動驗證 DTO，失敗時回傳 400 ProblemDetails
[Route("api/[controller]")]
[Authorize]                       // 全域已預設要求登入，這裡明確標示方便閱讀
public class IngredientsController(AppDbContext db) : ControllerBase   // AppDbContext 由 DI 注入
{
    // GET /api/ingredients：列出目前使用者可見的食材（AsNoTracking：唯讀查詢，不追蹤變更，效能較好）
    [HttpGet]
    public async Task<List<Ingredient>> GetAll() =>
        await VisibleIngredients().AsNoTracking().OrderBy(i => i.Id).ToListAsync();

    // GET /api/ingredients/1：查詢單一食材
    [HttpGet("{id:int}")]
    public async Task<ActionResult<Ingredient>> GetById(int id)
    {
        var ingredient = await VisibleIngredients().FirstOrDefaultAsync(i => i.Id == id);
        return ingredient is null ? NotFound() : ingredient;
    }

    // POST /api/ingredients：新增食材
    [HttpPost]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public async Task<ActionResult<Ingredient>> Create(IngredientRequest req)
    {
        // 店長：一律使用 Token 裡的門市，忽略請求中的 storeId（防止偽造）
        // 老闆：管理多家門市，必須在請求中指定要新增到哪一家
        var storeId = User.GetStoreScope() ?? req.StoreId;
        if (storeId is null)
            return Problem(statusCode: 400, title: "老闆新增食材時必須指定 storeId");
        if (!await db.Stores.AnyAsync(s => s.Id == storeId))
            return Problem(statusCode: 400, title: "指定的門市不存在");

        // 先檢查同門市內名稱是否重複，回傳清楚的 409，而不是讓資料庫唯一索引拋出 500
        if (await db.Ingredients.AnyAsync(i => i.StoreId == storeId && i.Name == req.Name.Trim()))
            return Problem(statusCode: 409, title: "食材名稱已存在");

        var ingredient = new Ingredient { StoreId = storeId.Value };
        req.ApplyTo(ingredient);
        db.Ingredients.Add(ingredient);
        await db.SaveChangesAsync();

        // 201 Created，並在 Location 標頭附上新資源的網址
        return CreatedAtAction(nameof(GetById), new { id = ingredient.Id }, ingredient);
    }

    // PUT /api/ingredients/1：修改食材（含樂觀鎖檢查）
    [HttpPut("{id:int}")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public async Task<ActionResult<Ingredient>> Update(int id, IngredientRequest req)
    {
        if (req.RowVersion is null)
            return Problem(statusCode: 400, title: "修改時必須提供 rowVersion");

        var ingredient = await VisibleIngredients().FirstOrDefaultAsync(i => i.Id == id);
        if (ingredient is null) return NotFound();

        // 第一道檢查：前端送來的版本和資料庫目前的版本不同，代表資料已被別人改過。
        // 少了這段時，若送來的值與現有資料完全相同，EF Core 會判斷「沒有變更」而不送出 UPDATE，
        // 樂觀鎖的 WHERE 條件也就不會執行，過期的請求反而會回 200。
        if (!ingredient.RowVersion.SequenceEqual(req.RowVersion))
            return Problem(statusCode: 409, title: "資料已被其他人修改，請重新整理後再試");

        // 第二道檢查：把「前端當時看到的版本」設為原始值；
        // SaveChanges 時 EF Core 會產生 UPDATE … WHERE Id = @id AND RowVersion = @原始值，
        // 擋下「讀取之後、寫入之前」剛好被別人改掉的情況
        db.Entry(ingredient).Property(i => i.RowVersion).OriginalValue = req.RowVersion;
        req.ApplyTo(ingredient);   // ApplyTo 不會修改 StoreId：食材不能透過修改搬到別家門市

        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            // 影響 0 筆：代表這段期間資料已被別人修改
            return Problem(statusCode: 409, title: "資料已被其他人修改，請重新整理後再試");
        }

        return ingredient;
    }

    // DELETE /api/ingredients/1：刪除食材（配方使用中則拒絕）
    [HttpDelete("{id:int}")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public async Task<IActionResult> Delete(int id)
    {
        var ingredient = await VisibleIngredients().FirstOrDefaultAsync(i => i.Id == id);
        if (ingredient is null) return NotFound();

        // 程式先擋一次，回傳清楚的訊息；資料庫的 RESTRICT 是第二道防線
        if (await db.RecipeItems.AnyAsync(r => r.IngredientId == id))
            return Problem(statusCode: 409, title: "此食材仍被商品配方使用，無法刪除");

        db.Ingredients.Remove(ingredient);
        await db.SaveChangesAsync();
        return NoContent();   // 204：刪除成功，不回傳內容
    }

    /// <summary>
    /// 目前使用者「看得到」的食材：老闆看全部，其他人只看自己門市。
    /// 所有查詢都從這裡出發，門市過濾集中在一處，新增查詢時不會漏掉。
    /// </summary>
    private IQueryable<Ingredient> VisibleIngredients()
    {
        var storeId = User.GetStoreScope();
        return storeId is null ? db.Ingredients : db.Ingredients.Where(i => i.StoreId == storeId);
    }
}
