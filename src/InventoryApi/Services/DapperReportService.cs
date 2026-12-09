using System.Data;
using Dapper;
using InventoryApi.Data;
using InventoryApi.Dtos;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace InventoryApi.Services;

/// <summary>
/// 每日營運快報的 Dapper 版本（PR 2-6）：同一支報表用手寫 SQL 再做一次，與 EF Core 版本（<see cref="ReportService"/>）對照。
/// </summary>
/// <remarks>
/// 兩種寫法的取捨（設計文件第 7 節）：
/// - EF Core：用 C# 寫查詢，有型別檢查、欄位改名時編譯器會抓到，適合大部分的 CRUD 與一般查詢
/// - Dapper（手寫 SQL）：SQL 完全由自己控制，可以直接拿到 SSMS 執行、看執行計畫、調整寫法，適合複雜的報表
///
/// 兩個版本只有「查出每天的加總」不同，組裝報表的規則共用 <see cref="DailySummaryBuilder"/>；
/// ReportEngineConsistencyTests 用大量隨機資料驗證兩者的結果完全相同。
/// 這個版本目前沒有開放成 API、也沒有註冊到 DI（兩者結果相同，前端不需要選擇），用於對照、一致性測試與 PR 2-7 的執行計畫比較，
/// 所以送到資料庫的 SQL 要盡量和 EF Core 產生的一樣，比較才公平（見下方三點）。
/// </remarks>
public class DapperReportService(AppDbContext db)
{
    // 寫法與 EF Core 版本相同的原則：
    // - WHERE 直接比較 UTC 欄位與範圍（不在欄位上套函式），索引才用得到
    // - GROUP BY 才把時間換成台灣日期：DATEADD(hour, 8, ...) 後取日期部分
    // - 門市條件分成「有指定門市」與「全部門市」兩份 SQL（見 BuildSql），與 EF Core 的做法相同
    // 所有值都以參數傳入，SQL 字串只由程式內固定的片段組成，沒有 SQL Injection 的風險。
    private const string ServeSql = """
        -- 1. 每天（台灣日期）的出餐份數、營業額、食材成本（出餐當時的售價與每份成本）
        SELECT CAST(DATEADD(hour, 8, r.CreatedAt) AS date) AS Day,
               SUM(r.Quantity)               AS Servings,
               SUM(r.Quantity * r.UnitPrice) AS Sales,
               SUM(r.Quantity * r.UnitCost)  AS Cost
        FROM ServeRecords r
        WHERE r.CreatedAt >= @ServeStart AND r.CreatedAt < @End {0}
        GROUP BY CAST(DATEADD(hour, 8, r.CreatedAt) AS date);
        """;

    private const string PurchaseSql = """
        -- 2. 每天（台灣日期）的進貨金額：實收數量 × 同一張叫貨單同一項食材的單價（拒收的不算）
        SELECT CAST(DATEADD(hour, 8, g.ReceivedAt) AS date) AS Day,
               SUM(l.AcceptedQty * ol.UnitCost)             AS Amount
        FROM GoodsReceipts g
        JOIN GoodsReceiptLines l   ON l.GoodsReceiptId = g.Id
        JOIN PurchaseOrderLines ol ON ol.PurchaseOrderId = g.PurchaseOrderId AND ol.IngredientId = l.IngredientId
        WHERE g.ReceivedAt >= @PurchaseStart AND g.ReceivedAt < @End {0}
        GROUP BY CAST(DATEADD(hour, 8, g.ReceivedAt) AS date);
        """;

    /// <summary>每日營運快報（結果與 <see cref="ReportService.DailySummaryAsync"/> 完全相同）</summary>
    public async Task<DailySummaryResponse> DailySummaryAsync(int? storeId, DateOnly from, DateOnly to)
    {
        // 出餐多查前 7 天（和上週同一天比較）；進貨只查期間內。與 EF Core 版本相同的範圍
        var (serveStart, end) = TaipeiCalendar.DayRangeUtc(from.AddDays(-7), to);
        var (purchaseStart, _) = TaipeiCalendar.DayRangeUtc(from, to);

        // 時間參數明確指定為 datetime2（與欄位型別相同，EF Core 也是這樣送）：
        // Dapper 預設會送成舊的 datetime 型別，SQL Server 要先做隱含轉換，執行計畫和 EF Core 版本就不一樣
        var parameters = new DynamicParameters();
        parameters.Add("ServeStart", serveStart, DbType.DateTime2);
        parameters.Add("PurchaseStart", purchaseStart, DbType.DateTime2);
        parameters.Add("End", end, DbType.DateTime2);
        if (storeId is int id)
            parameters.Add("StoreId", id, DbType.Int32);

        // 沿用 EF Core 的連線、目前的交易與指令逾時設定：
        // 在已開啟的交易（例如門市鎖）裡呼叫時，指令必須帶入同一個交易，否則 SqlClient 會拒絕執行
        var command = new CommandDefinition(BuildSql(storeId is not null), parameters,
            transaction: db.Database.CurrentTransaction?.GetDbTransaction(),
            commandTimeout: db.Database.GetCommandTimeout());
        // 兩段查詢一次往返；await using：非同步地關閉讀取器（Dapper 自己開的連線也一起關閉），不佔住執行緒
        await using var results = await db.Database.GetDbConnection().QueryMultipleAsync(command);

        // SQL 的 date 型別由 Dapper 讀成 DateTime，再轉成 DateOnly
        var serves = (await results.ReadAsync<ServeRow>())
            .ToDictionary(r => DateOnly.FromDateTime(r.Day), r => new DailyServeTotals(r.Servings, r.Sales, r.Cost));
        var purchases = (await results.ReadAsync<PurchaseRow>())
            .ToDictionary(r => DateOnly.FromDateTime(r.Day), r => r.Amount);

        return DailySummaryBuilder.Build(from, to, serves, purchases);
    }

    /// <summary>
    /// 組出兩段查詢。門市條件分成兩份 SQL，而不是寫成「(@StoreId IS NULL OR StoreId = @StoreId)」：
    /// 那種萬用條件會讓 SQL Server 對「全部門市」與「單一門市」共用同一份快取的執行計畫，
    /// 先以全部門市執行時編出的「掃描整張表」計畫，查單一門市時也會沿用。EF Core 也是依參數是否為 null 產生兩份 SQL
    /// </summary>
    private static string BuildSql(bool byStore) =>
        string.Format(ServeSql, byStore ? "AND r.StoreId = @StoreId" : "") + "\n" +
        string.Format(PurchaseSql, byStore ? "AND g.StoreId = @StoreId" : "");

    // Dapper 依欄位名稱對應到屬性（SQL 的 AS 別名要與屬性名稱相同）
    private sealed record ServeRow(DateTime Day, int Servings, decimal Sales, decimal Cost);
    private sealed record PurchaseRow(DateTime Day, decimal Amount);
}
