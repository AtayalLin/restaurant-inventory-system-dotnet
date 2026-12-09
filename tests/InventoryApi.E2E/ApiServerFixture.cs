using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using InventoryApi.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Playwright;

namespace InventoryApi.E2E;

/// <summary>
/// 端對端測試的環境：把 API 當成真正的程式啟動（獨立的程序、真實的 HTTP 埠號），再用 Playwright 呼叫。
/// </summary>
/// <remarks>
/// 與 tests/InventoryApi.Tests 的整合測試不同：
/// - 整合測試用 WebApplicationFactory 在記憶體中執行 API，逐條驗證業務規則，速度快
/// - 這裡驗證「真正部署起來的程式」：讀取環境變數設定、Kestrel 監聽埠號、完整的業務流程能走完
/// 取代每個 PR 最後用 curl 手動跑的驗證，之後每個 PR 都能一鍵重跑（dotnet test）。
/// 使用專用的 InventoryDb_E2E 資料庫：開始前重建、結束後刪除，不影響開發資料與整合測試。
/// </remarks>
public sealed class ApiServerFixture : IAsyncLifetime
{
    /// <summary>E2E 專用的 JWT 簽章金鑰，與開發、正式環境無關</summary>
    private const string TestJwtKey = "e2e-only-signing-key-0123456789-abcdefghij";

    /// <summary>種子資料中示範帳號的密碼</summary>
    public const string DemoPassword = "Demo@1234";

    private readonly StringBuilder _apiOutput = new();   // API 的主控台輸出：啟動失敗時附在錯誤訊息裡，方便排查
    private string _connectionString = "";
    private Process? _api;
    private IPlaywright? _playwright;

    public string BaseUrl { get; private set; } = "";

    public async Task InitializeAsync()
    {
        _connectionString = BuildConnectionString();
        await using (var db = CreateContext())
        {
            await db.Database.EnsureDeletedAsync();
            await db.Database.MigrateAsync();   // 與正式環境相同的遷移，種子資料（示範帳號、食材）也會建立
        }

        BaseUrl = $"http://127.0.0.1:{GetFreePort()}";
        _api = StartApi();
        await WaitUntilReadyAsync();

        _playwright = await Playwright.CreateAsync();
    }

    /// <summary>未登入的 API 用戶端</summary>
    public Task<IAPIRequestContext> AnonymousAsync() =>
        _playwright!.APIRequest.NewContextAsync(new() { BaseURL = BaseUrl });

    /// <summary>以示範帳號登入，回傳已帶好 Bearer Token 的 API 用戶端</summary>
    public async Task<IAPIRequestContext> LoginAsAsync(string username)
    {
        await using var anonymous = await AnonymousAsync();
        var response = await anonymous.PostAsync("/api/auth/login",
            new() { DataObject = new { username, password = DemoPassword } });
        if (!response.Ok)
            throw new InvalidOperationException($"{username} 登入失敗：{response.Status} {await response.TextAsync()}");

        var token = (await response.JsonAsync())!.Value.GetProperty("accessToken").GetString();
        return await _playwright!.APIRequest.NewContextAsync(new()
        {
            BaseURL = BaseUrl,
            ExtraHTTPHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" },
        });
    }

    public async Task DisposeAsync()
    {
        _playwright?.Dispose();
        if (_api is { HasExited: false })
        {
            _api.Kill(entireProcessTree: true);
            await _api.WaitForExitAsync();
        }
        _api?.Dispose();

        await using var db = CreateContext();
        await db.Database.EnsureDeletedAsync();
    }

    // ---------- 內部方法 ----------

    /// <summary>
    /// 以獨立的程序啟動已建置好的 API，設定全部透過環境變數傳入（與部署到伺服器時相同的方式）
    /// </summary>
    private Process StartApi()
    {
        var apiDll = typeof(Program).Assembly.Location;   // 專案參考會先建置 API，輸出到這個測試專案的資料夾
        var startInfo = new ProcessStartInfo("dotnet", $"\"{apiDll}\"")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(apiDll)!,
        };
        startInfo.Environment["ASPNETCORE_URLS"] = BaseUrl;
        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        startInfo.Environment["ConnectionStrings__Default"] = _connectionString;   // 環境變數優先於 User Secrets
        startInfo.Environment["Jwt__Key"] = TestJwtKey;
        // 前端建置在 src/InventoryApi/wwwroot（不複製到測試的輸出資料夾），直接指定網站根目錄
        startInfo.Environment["ASPNETCORE_WEBROOT"] = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/InventoryApi/wwwroot"));

        var process = Process.Start(startInfo) ?? throw new InvalidOperationException("無法啟動 API");
        process.OutputDataReceived += (_, e) => { lock (_apiOutput) _apiOutput.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { lock (_apiOutput) _apiOutput.AppendLine(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    /// <summary>等到 API 開始回應（任何 HTTP 狀態碼都代表已啟動，例如未登入的 401），最多 60 秒</summary>
    private async Task WaitUntilReadyAsync()
    {
        using var http = new HttpClient { BaseAddress = new Uri(BaseUrl), Timeout = TimeSpan.FromSeconds(2) };
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            if (_api!.HasExited)
                throw new InvalidOperationException($"API 啟動失敗（結束代碼 {_api.ExitCode}）：\n{_apiOutput}");
            try
            {
                await http.GetAsync("/api/settings");
                return;
            }
            catch (HttpRequestException) { }   // 還沒開始監聽
            catch (TaskCanceledException) { }  // 回應逾時
            await Task.Delay(250);
        }
        throw new TimeoutException($"API 在 60 秒內沒有開始回應：\n{_apiOutput}");
    }

    /// <summary>向作業系統要一個目前沒人使用的埠號，避免和開發中的 API（5245）或其他程式衝突</summary>
    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private AppDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(_connectionString).Options);

    private static string BuildConnectionString()
    {
        // 與整合測試相同：讀取 API 專案的 User Secrets，密碼不寫在程式碼裡
        var config = new ConfigurationBuilder().AddUserSecrets<AppDbContext>().AddEnvironmentVariables().Build();
        var devConnection = config.GetConnectionString("Default")
            ?? throw new InvalidOperationException("找不到 ConnectionStrings:Default，請先設定 User Secrets");

        var connection = devConnection.Replace("Database=InventoryDb;", "Database=InventoryDb_E2E;");
        // 安全檢查：確定已經換成 E2E 資料庫，才允許「刪除資料庫」，避免誤刪開發資料
        if (!connection.Contains("Database=InventoryDb_E2E;"))
            throw new InvalidOperationException("連線字串未切換到 E2E 資料庫，已中止以保護開發資料");
        return connection;
    }
}

/// <summary>所有 E2E 測試共用同一個 API 程序與資料庫（只啟動一次），並依序執行</summary>
[CollectionDefinition(Name)]
public class E2ECollection : ICollectionFixture<ApiServerFixture>
{
    public const string Name = "E2E";
}

/// <summary>Playwright 回應的小工具：讀取 JSON 內容</summary>
public static class ApiResponseExtensions
{
    public static async Task<JsonElement> JsonBodyAsync(this IAPIResponse response) =>
        (await response.JsonAsync()) ?? throw new InvalidOperationException($"回應沒有 JSON 內容：{response.Status}");
}
