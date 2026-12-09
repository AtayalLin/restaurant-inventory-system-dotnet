using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using InventoryApi.Auth;
using InventoryApi.Dtos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace InventoryApi.Tests;

/// <summary>
/// 登入、Token 驗證、角色權限與多門市隔離的整合測試（透過真實 HTTP 請求）。
///
/// 種子資料：
/// - 高雄總店(1)：食材 1～3、商品 1「高麗菜炒肉飯」
/// - 左營店(2)：食材 101「雞蛋」、商品 101「荷包蛋」
/// - 帳號（密碼皆 Demo@1234）：boss＝老闆、manager1＝總店店長、staff1＝總店員工、manager2＝左營店店長
/// </summary>
[Collection(DatabaseCollection.Name)]
public class AuthorizationTests(DatabaseFixture db, ApiFactory api)
{
    private const int OtherStoreIngredientId = 101;   // 左營店的食材，manager1 不應碰得到
    private const int OtherStoreProductId = 101;      // 左營店的商品

    // ==================== 登入 ====================

    [Fact]
    public async Task 正確帳密_回傳Token_且Token可取得身分資訊()
    {
        var client = api.CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Username = "manager1", Password = ApiFactory.DemoPassword });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var login = await response.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.Equal(Roles.Manager, login!.Role);
        Assert.Equal(1, login.StoreId);

        // 用拿到的 Token 呼叫 /me，確認 Token 內容正確
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        var me = await client.GetFromJsonAsync<CurrentUserResponse>("/api/auth/me");
        // 權限清單另外由 PermissionTests 驗證；record 內的清單是參考比較，這裡逐欄比對身分
        Assert.Equal((2, "manager1", Roles.Manager, (int?)1), (me!.Id, me.Username, me.Role, me.StoreId));
    }

    [Fact]
    public async Task 密碼錯誤與帳號不存在_回傳相同的401訊息_不洩漏帳號是否存在()
    {
        var client = api.CreateClient();

        var wrongPassword = await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Username = "manager1", Password = "wrong-password" });
        var unknownUser = await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Username = "no-such-user", Password = ApiFactory.DemoPassword });

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownUser.StatusCode);
        var a = await wrongPassword.Content.ReadFromJsonAsync<ProblemDetails>();
        var b = await unknownUser.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal(a!.Title, b!.Title);
    }

    // ==================== Token 驗證（401） ====================

    [Fact]
    public async Task 未帶Token_回傳401_且為ProblemDetails格式()
    {
        var response = await api.CreateClient().GetAsync("/api/ingredients");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task 用其他金鑰偽造的Token_回傳401()
    {
        // 模擬攻擊者自行簽發一張「老闆」Token：內容完全正確，但不知道真正的金鑰
        var forged = CreateToken(key: "attacker-guessed-key-0123456789-abcdefghij", expires: DateTime.UtcNow.AddHours(1));

        var response = await SendWithToken(forged, "/api/ingredients");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task 已過期的Token_回傳401()
    {
        // 金鑰正確，但已過期 5 分鐘（超過 30 秒的容許誤差）
        var expired = CreateToken(key: ApiFactory.TestJwtKey, expires: DateTime.UtcNow.AddMinutes(-5));

        var response = await SendWithToken(expired, "/api/ingredients");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ==================== 角色權限（403） ====================

    [Fact]
    public async Task 員工新增食材_回傳403()
    {
        var staff = await api.CreateClientAsAsync("staff1");

        var response = await staff.PostAsJsonAsync("/api/ingredients", NewIngredient());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task 員工可以查詢食材與出餐()
    {
        await ResetHeadStoreStockAsync();
        var staff = await api.CreateClientAsAsync("staff1");

        var list = await staff.GetAsync("/api/ingredients");
        var serve = await staff.PostAsJsonAsync("/api/products/1/serve", new ServeRequest { Quantity = 1 });

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal(HttpStatusCode.OK, serve.StatusCode);
    }

    // ==================== 多門市隔離 ====================

    [Fact]
    public async Task 店長只看得到自己門市的食材()
    {
        var manager1 = await api.CreateClientAsAsync("manager1");
        var manager2 = await api.CreateClientAsAsync("manager2");

        var store1Items = await manager1.GetFromJsonAsync<List<IngredientDto>>("/api/ingredients");
        var store2Items = await manager2.GetFromJsonAsync<List<IngredientDto>>("/api/ingredients");

        Assert.NotEmpty(store1Items!);
        Assert.All(store1Items!, i => Assert.Equal(1, i.StoreId));
        Assert.NotEmpty(store2Items!);
        Assert.All(store2Items!, i => Assert.Equal(2, i.StoreId));
    }

    [Fact]
    public async Task 店長查詢修改刪除他店食材_一律回傳404()
    {
        var manager1 = await api.CreateClientAsAsync("manager1");
        var url = $"/api/ingredients/{OtherStoreIngredientId}";

        var get = await manager1.GetAsync(url);
        var put = await manager1.PutAsJsonAsync(url, NewIngredient() with { RowVersion = [0, 0, 0, 0, 0, 0, 0, 1] });
        var delete = await manager1.DeleteAsync(url);

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);

        // 再次確認：左營店的食材沒有被改動
        await using var ctx = db.CreateContext();
        var egg = await ctx.Ingredients.AsNoTracking().SingleAsync(i => i.Id == OtherStoreIngredientId);
        Assert.Equal("雞蛋", egg.Name);
    }

    [Fact]
    public async Task 店長出餐他店商品_回傳404且不扣他店庫存()
    {
        var manager1 = await api.CreateClientAsAsync("manager1");
        var before = await GetStockAsync(OtherStoreIngredientId);

        var response = await manager1.PostAsJsonAsync(
            $"/api/products/{OtherStoreProductId}/serve", new ServeRequest { Quantity = 1 });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(before, await GetStockAsync(OtherStoreIngredientId));
    }

    [Fact]
    public async Task 店長新增食材時偽造storeId_仍寫入自己的門市()
    {
        var manager1 = await api.CreateClientAsAsync("manager1");

        // 總店店長在請求中指定左營店，後端應忽略並使用 Token 中的門市
        var response = await manager1.PostAsJsonAsync("/api/ingredients", NewIngredient() with { StoreId = 2 });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<IngredientDto>();
        Assert.Equal(1, created!.StoreId);
    }

    // ==================== 老闆 ====================

    [Fact]
    public async Task 老闆看得到所有門市的食材()
    {
        var boss = await api.CreateClientAsAsync("boss");

        var items = await boss.GetFromJsonAsync<List<IngredientDto>>("/api/ingredients");

        Assert.Contains(items!, i => i.StoreId == 1);
        Assert.Contains(items!, i => i.StoreId == 2);
    }

    [Fact]
    public async Task 老闆新增食材_必須指定門市_並寫入指定的門市()
    {
        var boss = await api.CreateClientAsAsync("boss");

        var withoutStore = await boss.PostAsJsonAsync("/api/ingredients", NewIngredient());
        var withStore = await boss.PostAsJsonAsync("/api/ingredients", NewIngredient() with { StoreId = 2 });

        Assert.Equal(HttpStatusCode.BadRequest, withoutStore.StatusCode);
        Assert.Equal(HttpStatusCode.Created, withStore.StatusCode);
        Assert.Equal(2, (await withStore.Content.ReadFromJsonAsync<IngredientDto>())!.StoreId);
    }

    // ---------- 測試輔助 ----------

    /// <summary>API 回傳的食材（只取測試需要的欄位）</summary>
    private record IngredientDto(int Id, int StoreId, string Name);

    /// <summary>新增食材的請求內容；名稱加上亂數，避免和其他測試新增的資料重複</summary>
    private record IngredientBody(string Name, string Unit, decimal Stock, decimal SafetyStock,
        decimal MinOrderQty, int? StoreId = null, byte[]? RowVersion = null);

    private static IngredientBody NewIngredient() =>
        new($"測試食材-{Guid.NewGuid():N}"[..20], "g", 100, 10, 50);

    /// <summary>自行簽發 Token，用來模擬偽造或過期的情況</summary>
    private static string CreateToken(string key, DateTime expires) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([new Claim(AppClaims.UserId, "1"), new Claim(AppClaims.Role, Roles.Owner)]),
            Issuer = "InventoryApi",
            Audience = "InventoryApi.Clients",
            NotBefore = expires.AddHours(-2),
            IssuedAt = expires.AddHours(-2),
            Expires = expires,
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha256),
        });

    private Task<HttpResponseMessage> SendWithToken(string token, string url)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.GetAsync(url);
    }

    /// <summary>
    /// 把總店食材庫存恢復為種子值：同一 Collection 的測試執行順序不固定，
    /// 前一個測試可能把庫存設得很低，導致這裡的出餐變成 422
    /// </summary>
    private async Task ResetHeadStoreStockAsync()
    {
        await using var ctx = db.CreateContext();
        await ctx.Ingredients.Where(i => i.Id <= 3).ExecuteUpdateAsync(s => s.SetProperty(i => i.Stock, 99999m));
    }

    private async Task<decimal> GetStockAsync(int ingredientId)
    {
        await using var ctx = db.CreateContext();
        return await ctx.Ingredients.Where(i => i.Id == ingredientId).Select(i => i.Stock).SingleAsync();
    }
}
