using InventoryApi.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace InventoryApi.Tests;

/// <summary>
/// 所有連資料庫的測試類別都標上 [Collection(DatabaseCollection.Name)]：
/// 1. 共用同一個測試資料庫（只建立、刪除一次）
/// 2. 同一 Collection 內的測試「依序」執行。xUnit 預設會平行執行不同的測試類別，
///    若各自建立／刪除同名的測試資料庫，會互相刪掉對方正在用的資料庫
/// </summary>
[CollectionDefinition(Name)]
public class DatabaseCollection : ICollectionFixture<DatabaseFixture>, ICollectionFixture<ApiFactory>
{
    public const string Name = "Database";
}

/// <summary>
/// 測試專用資料庫：與開發用的 InventoryDb 分開，名稱為 InventoryDb_Test。
/// 執行測試前砍掉重建，結束後刪除，不影響手動測試的資料。
/// </summary>
public class DatabaseFixture : IDisposable
{
    /// <summary>測試資料庫的連線字串；ApiFactory 也使用同一個，讓 API 連到測試資料庫</summary>
    public static readonly Lazy<string> TestConnectionString = new(BuildConnectionString);

    public string ConnectionString => TestConnectionString.Value;

    public DatabaseFixture()
    {
        using var db = CreateContext();
        db.Database.EnsureDeleted();   // 刪除上次殘留的測試資料庫
        db.Database.Migrate();         // 套用與正式相同的遷移，種子資料（含示範帳號）也會一起建立
    }

    /// <summary>每次呼叫都建立新的 DbContext，模擬不同的 HTTP 請求</summary>
    public AppDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(ConnectionString).Options);

    public void Dispose()
    {
        using var db = CreateContext();
        db.Database.EnsureDeleted();   // 測試結束後清除測試資料庫
    }

    private static string BuildConnectionString()
    {
        // 讀取 API 專案的 User Secrets，密碼不寫在測試程式碼裡；CI（GitHub Actions）沒有 User Secrets，改用環境變數 ConnectionStrings__Default
        var config = new ConfigurationBuilder().AddUserSecrets<AppDbContext>().AddEnvironmentVariables().Build();
        var devConnection = config.GetConnectionString("Default")
            ?? throw new InvalidOperationException("找不到 ConnectionStrings:Default，請先設定 User Secrets（或環境變數 ConnectionStrings__Default）");

        // 把資料庫名稱換成測試專用的
        var connection = devConnection.Replace("Database=InventoryDb;", "Database=InventoryDb_Test;");

        // 安全檢查：確定已經換成測試資料庫，才允許執行「刪除資料庫」，避免誤刪開發資料
        if (!connection.Contains("Database=InventoryDb_Test;"))
            throw new InvalidOperationException("連線字串未切換到測試資料庫，已中止以保護開發資料");

        return connection;
    }
}
