using System.Net.Http.Headers;
using System.Net.Http.Json;
using InventoryApi.Dtos;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace InventoryApi.Tests;

/// <summary>
/// 在記憶體中啟動整個 API（含中介軟體、認證、授權），以真實的 HTTP 請求測試。
/// 與直接呼叫 Service 的測試不同，這裡能驗證 [Authorize]、Token 驗證、狀態碼等「接線」是否正確。
/// </summary>
public class ApiFactory : WebApplicationFactory<Program>
{
    /// <summary>測試專用的簽章金鑰，只用於測試，與開發、正式環境的金鑰無關</summary>
    public const string TestJwtKey = "test-only-signing-key-0123456789-abcdefghij";

    /// <summary>種子資料中示範帳號的密碼</summary>
    public const string DemoPassword = "Demo@1234";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // 覆寫設定：連到測試資料庫、使用測試金鑰
        builder.UseSetting("ConnectionStrings:Default", DatabaseFixture.TestConnectionString.Value);
        builder.UseSetting("Jwt:Key", TestJwtKey);
    }

    /// <summary>以示範帳號登入，回傳已帶好 Bearer Token 的 HttpClient</summary>
    public async Task<HttpClient> CreateClientAsAsync(string username)
    {
        var client = CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Username = username, Password = DemoPassword });
        response.EnsureSuccessStatusCode();

        var login = await response.Content.ReadFromJsonAsync<LoginResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login!.AccessToken);
        return client;
    }
}
