using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;

namespace InventoryApi.Tests;

/// <summary>
/// 上線準備（階段 4）：健康檢查、正式環境停用公開密碼的示範帳號、前端頁面不需要登入就能載入
/// </summary>
[Collection(DatabaseCollection.Name)]
public class DeploymentTests(DatabaseFixture db, ApiFactory api)
{
    [Fact]
    public async Task 健康檢查不需要登入_連得到資料庫回Healthy()
    {
        var response = await api.CreateClient().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task 停用示範帳號時_示範帳號不能登入_訊息和密碼錯誤相同_一般帳號照常登入()
    {
        using var production = api.WithWebHostBuilder(b => b.UseSetting("DemoAccounts:Enabled", "false"));
        var client = production.CreateClient();

        var demo = await client.PostAsJsonAsync("/api/auth/login", new { username = "boss", password = ApiFactory.DemoPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, demo.StatusCode);
        Assert.Contains("帳號或密碼錯誤", await demo.Content.ReadAsStringAsync());

        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);   // 不是示範帳號
        var normal = await client.PostAsJsonAsync("/api/auth/login", new { username = managerName, password = ApiFactory.DemoPassword });
        Assert.Equal(HttpStatusCode.OK, normal.StatusCode);
    }

    [Fact]
    public async Task 前端頁面不需要登入就能載入_資料API仍然要登入()
    {
        var client = api.CreateClient();
        var page = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("餐飲進銷存", await page.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/ingredients")).StatusCode);
    }
}
