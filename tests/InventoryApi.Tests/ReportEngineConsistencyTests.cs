using System.Text.Json;
using InventoryApi.Models;
using InventoryApi.Services;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Tests;

/// <summary>
/// 同一支報表的兩種寫法，結果必須完全相同（PR 2-6）：EF Core（LINQ 轉成 SQL）與 Dapper（手寫 SQL）。
/// </summary>
/// <remarks>
/// 用固定的亂數種子產生大量資料（每次執行都一樣，失敗時可以重現），刻意包含：
/// - 台灣午夜前後的時間（UTC 15:59:59 與 16:00:00），驗證兩邊的切日完全一致
/// - 小數位數很多的售價與成本（售價 2 位、每份成本 6 位、叫貨單價 4 位），驗證加總與四捨五入一致
/// - 收貨的拒收（只有實收算進貨金額）、兩家門市、沒有資料的期間
/// 比較方式：把兩邊的回應序列化成 JSON 後比較字串，每一個欄位、每一天都要相同。
/// </remarks>
[Collection(DatabaseCollection.Name)]
public class ReportEngineConsistencyTests(DatabaseFixture db)
{
    [Fact]
    public async Task 每日營運快報_EF_Core與Dapper的結果完全相同()
    {
        var a = await SeedStoreAsync(seed: 2026);
        var b = await SeedStoreAsync(seed: 1203);
        // 先確認比對用的資料真的包含要驗證的情況：資料若缺少這些情況，兩邊「相同」也證明不了什麼
        await AssertCoversEdgeCasesAsync(a);
        await AssertCoversEdgeCasesAsync(b);

        var cases = new (int? StoreId, string From, string To)[]
        {
            (a, "2026-10-01", "2026-10-31"),   // 整個月
            (b, "2026-10-01", "2026-10-31"),
            // 全部門市：也包含其他測試留下的資料，結果取決於測試的執行順序，無法只靠亂數種子重現；
            // 保留這個案例，是因為「沒有門市條件」的那一份 SQL 只有這裡會執行到
            (null, "2026-10-01", "2026-10-31"),
            (a, "2026-10-15", "2026-10-15"),   // 單日
            (a, "2026-10-08", "2026-10-14"),   // 一週（前 7 天的資料用來和上週比較）
            (b, "2026-11-02", "2026-11-08"),   // 期間內沒有資料、只有上週有資料（資料最晚到台灣 11/1）
            (a, "2026-09-01", "2026-09-07"),   // 完全沒有資料
        };

        foreach (var (storeId, from, to) in cases)
        {
            var (efCore, dapper) = await RunBothAsync(storeId, DateOnly.Parse(from), DateOnly.Parse(to));
            Assert.True(efCore == dapper, $"門市 {storeId?.ToString() ?? "全部"}、{from}～{to} 的結果不同\nEF Core：{efCore}\nDapper：{dapper}");
        }
    }

    [Fact]
    public async Task Dapper版本在已開啟的交易中也能執行_沿用EF_Core的交易()
    {
        // 例如在門市鎖（StoreLock）開啟的交易裡呼叫：Dapper 的指令要帶入 EF Core 目前的交易，否則 SqlClient 會拒絕執行；
        // 而且要真的在「同一個」交易裡讀資料：交易內剛寫入、還沒提交的資料，只有同一個交易看得到
        var a = await SeedStoreAsync(seed: 11);
        await using var ctx = db.CreateContext();
        await using var transaction = await ctx.Database.BeginTransactionAsync();
        var productId = await ctx.ServeRecords.Where(r => r.StoreId == a).Select(r => r.ProductId).FirstAsync();
        ctx.ServeRecords.Add(new ServeRecord
        {
            StoreId = a, ProductId = productId, Quantity = 1000, UnitPrice = 1m, UnitCost = 0.5m,
            CreatedAt = new DateTime(2026, 10, 10, 4, 0, 0, DateTimeKind.Utc),   // 還沒提交
        });
        await ctx.SaveChangesAsync();
        var (from, to) = (new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31));

        var dapper = await new DapperReportService(ctx).DailySummaryAsync(a, from, to);
        var efCore = await new ReportService(ctx, new StockLevelService(ctx, TimeProvider.System)).DailySummaryAsync(a, from, to);

        // 讀得到未提交的那筆：隨機資料每筆只有 1～5 份，一天的合計遠小於 1000，所以至少 1000 代表包含了那筆
        Assert.True(dapper.Days.Single(d => d.Date == new DateOnly(2026, 10, 10)).Servings >= 1000);
        Assert.Equal(JsonSerializer.Serialize(efCore), JsonSerializer.Serialize(dapper));   // 與同一個交易裡的 EF Core 結果相同
    }

    // ---------- 測試輔助 ----------

    /// <summary>這家門市的種子資料包含台灣午夜前後的出餐，以及部分拒收的收貨</summary>
    private async Task AssertCoversEdgeCasesAsync(int storeId)
    {
        await using var ctx = db.CreateContext();
        var serveTimes = await ctx.ServeRecords.Where(r => r.StoreId == storeId).Select(r => r.CreatedAt).ToListAsync();

        Assert.True(serveTimes.Count >= 100);
        Assert.Contains(serveTimes, t => t.TimeOfDay == new TimeSpan(15, 59, 59));   // 台灣 23:59:59
        Assert.Contains(serveTimes, t => t.TimeOfDay == new TimeSpan(16, 0, 0));     // 台灣隔天 00:00:00
        Assert.True(await ctx.GoodsReceipts.Where(g => g.StoreId == storeId)
            .SelectMany(g => g.Lines).AnyAsync(l => l.RejectedQty > 0 && l.AcceptedQty > 0));   // 有部分拒收的收貨
    }

    private async Task<(string EfCore, string Dapper)> RunBothAsync(int? storeId, DateOnly from, DateOnly to)
    {
        await using var ctx = db.CreateContext();
        var stockLevels = new StockLevelService(ctx, TimeProvider.System);
        var efCore = await new ReportService(ctx, stockLevels).DailySummaryAsync(storeId, from, to);
        var dapper = await new DapperReportService(ctx).DailySummaryAsync(storeId, from, to);
        return (JsonSerializer.Serialize(efCore), JsonSerializer.Serialize(dapper));
    }

    /// <summary>
    /// 建立一家門市，並用固定的亂數種子寫入 2026 年 10 月的出餐與收貨紀錄。
    /// 時間有一半落在台灣午夜前後（UTC 15:59:59、16:00:00），其餘隨機分布
    /// </summary>
    private async Task<int> SeedStoreAsync(int seed)
    {
        var random = new Random(seed);
        await using var ctx = db.CreateContext();
        var store = new Store { Name = $"一致性-{Guid.NewGuid():N}"[..20] };
        ctx.Stores.Add(store);
        await ctx.SaveChangesAsync();

        var user = new AppUser { Username = $"cons-{Guid.NewGuid():N}"[..20], Role = Auth.Roles.Manager, StoreId = store.Id, PasswordHash = "-" };
        var ingredient = new Ingredient { StoreId = store.Id, Name = "食材", Unit = "g", UnitCost = 0.1234m };
        var product = new Product { StoreId = store.Id, Name = "商品", Price = 100, Source = ProductSource.StoreExclusive };
        ctx.AddRange(user, ingredient, product);
        await ctx.SaveChangesAsync();

        for (var i = 0; i < 150; i++)
            ctx.ServeRecords.Add(new ServeRecord
            {
                StoreId = store.Id, ProductId = product.Id, Quantity = random.Next(1, 6),
                UnitPrice = Math.Round((decimal)random.NextDouble() * 500, 2),
                UnitCost = Math.Round((decimal)random.NextDouble() * 200, 6),
                CreatedAt = RandomTime(random),
            });

        for (var i = 0; i < 20; i++)
        {
            var orderLine = new PurchaseOrderLine
            {
                IngredientId = ingredient.Id, OrderedQty = 1000, ReceivedQty = 0,
                UnitCost = Math.Round((decimal)random.NextDouble() * 10, 4),
            };
            var order = new PurchaseOrder
            {
                StoreId = store.Id, Status = PurchaseOrderStatus.PartiallyReceived, CreatedByUserId = user.Id,
                CreatedAt = DateTime.UtcNow, SubmittedAt = DateTime.UtcNow, ApprovalReason = "一致性測試", Lines = [orderLine],
            };
            ctx.PurchaseOrders.Add(order);
            await ctx.SaveChangesAsync();

            var accepted = random.Next(0, 800);
            var rejected = accepted == 0 ? 50 : random.Next(0, 100);   // 實收與拒收不可同時為 0
            ctx.GoodsReceipts.Add(new GoodsReceipt
            {
                PurchaseOrderId = order.Id, StoreId = store.Id, ReceivedByUserId = user.Id, ReceivedAt = RandomTime(random),
                Lines = [new GoodsReceiptLine
                {
                    IngredientId = ingredient.Id, AcceptedQty = accepted, RejectedQty = rejected,
                    RejectReason = rejected > 0 ? "測試拒收" : null,
                }],
            });
        }
        await ctx.SaveChangesAsync();
        return store.Id;
    }

    /// <summary>2026 年 10 月的隨機時間；一半剛好落在台灣午夜的前一秒或那一刻</summary>
    private static DateTime RandomTime(Random random)
    {
        var day = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(random.Next(0, 31));
        return random.Next(4) switch
        {
            0 => day.AddHours(15).AddMinutes(59).AddSeconds(59),   // 台灣 23:59:59
            1 => day.AddHours(16),                                 // 台灣隔天 00:00:00
            _ => day.AddSeconds(random.Next(0, 86400)),
        };
    }
}
