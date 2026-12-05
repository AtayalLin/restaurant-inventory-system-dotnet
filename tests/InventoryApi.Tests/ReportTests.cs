using System.Net;
using System.Net.Http.Json;
using InventoryApi.Models;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Tests;

/// <summary>
/// 營運報表的整合測試（PR 2-5），透過真實 HTTP 請求驗證。
///
/// 報表摘要（設計文件 3.8）：
/// - 每日營運快報：每天的出餐份數、營業額、食材成本與成本率、進貨金額，並和上週同一天比較
/// - 商品銷售排行：每項商品的份數、營業額、成本率、毛利、營業額占比
/// - 食材消耗：理論用量（出餐依配方扣的量）、進貨量、理論成本
/// - 低庫存清單：低於安全庫存的食材與建議叫貨量（員工也看得到）
/// 規則：期間以台灣日期計算（含頭尾）；營業額與成本用出餐「當時」的售價與每份成本；
/// 店長只能看自己門市，老闆可以指定門市或看全部；員工只能看低庫存清單。
///
/// 需要控制時間的測試，直接在資料庫寫入過去日期的出餐紀錄；每個測試都在自己的測試門市進行。
/// </summary>
[Collection(DatabaseCollection.Name)]
public class ReportTests(DatabaseFixture db, ApiFactory api)
{
    // ==================== 出餐紀錄的售價與成本快照 ====================

    [Fact]
    public async Task 出餐記錄當時的售價與每份成本_之後改價或食材漲價不影響過去的報表()
    {
        var s = await SetUpAsync();
        await ServeAsync(s.Manager, s.FriedRiceId, 2);   // 售價 100、每份成本 30（白飯 200g × 0.1 ＋ 蛋 2 顆 × 5）

        // 之後店長調高售價、總部調漲食材單價
        var price = await s.Manager.PatchAsJsonAsync($"/api/products/{s.FriedRiceId}/store-settings", new { price = 150m });
        Assert.Equal(HttpStatusCode.OK, price.StatusCode);
        await SetUnitCostAsync(s.RiceId, 1m);

        var report = await GetAsync<List<ProductSalesDto>>(s.Manager, $"/api/reports/product-sales?from={TestStartDate}&to={Today}");

        var row = Assert.Single(report);
        Assert.Equal((2, 200m, 60m), (row.Servings, row.Sales, row.FoodCost));   // 仍是出餐當時的 100 元與 30 元
    }

    [Fact]
    public async Task 配方裡有多項最昂貴的食材也能出餐_成本快照不會超出欄位範圍()
    {
        // 用量與單價都是 API 允許的上限（999999）：每一項每份成本約 1 兆，兩項加起來約 2 兆。
        // 配方用量有 2 位小數、單價有 4 位小數，每份成本最多 6 位小數，欄位要放得下整數位數與小數位數
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        var saffron = await CreateIngredientAsync(boss, s.StoreId, "番紅花", "g", stock: 99999999, safetyStock: 0, unitCost: 999999m);
        var truffle = await CreateIngredientAsync(boss, s.StoreId, "松露", "g", stock: 99999999, safetyStock: 0, unitCost: 999999m);
        var dish = await CreateProductAsync(s.Manager, "頂級燉飯", 999999m, (saffron, 999999m), (truffle, 999999m));

        await ServeAsync(s.Manager, dish, 1);

        var row = (await GetAsync<List<ProductSalesDto>>(s.Manager, $"/api/reports/product-sales?from={TestStartDate}&to={Today}"))
            .Single(r => r.ProductId == dish);
        Assert.Equal(1_999_996_000_002m, row.FoodCost);   // 2 ×（999999 × 999999）
    }

    [Fact]
    public async Task 只有期初庫存與手動調整紀錄的食材可以刪除_例如建錯的食材()
    {
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        var typo = await CreateIngredientAsync(boss, s.StoreId, "打錯的食材", "g", stock: 10000, safetyStock: 0, unitCost: 0);
        var current = await s.Manager.GetFromJsonAsync<IngredientDto>($"/api/ingredients/{typo}");
        await s.Manager.PutAsJsonAsync($"/api/ingredients/{typo}",
            new { name = current!.Name, unit = current.Unit, stock = 1000m, safetyStock = 0m, rowVersion = current.RowVersion });   // 修正庫存

        // 從來沒出過餐、沒進過貨：調整紀錄只是建立時的修正，跟著食材一起刪除，不會留下指向不存在食材的紀錄
        var response = await s.Manager.DeleteAsync($"/api/ingredients/{typo}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await using var ctx = db.CreateContext();
        Assert.False(await ctx.StockLogs.AnyAsync(l => l.IngredientId == typo));
    }

    [Fact]
    public async Task 已有庫存異動紀錄的食材不能刪除_否則消耗報表會漏掉它的歷史用量()
    {
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        await ServeAsync(s.Manager, s.EggSoupId, 1);   // 蛋有了出餐的異動紀錄
        // 把蛋從所有配方移除：配方不再使用，以前就可以刪除了
        await using (var ctx = db.CreateContext())
            await ctx.RecipeItems.Where(r => r.IngredientId == s.EggId).ExecuteDeleteAsync();

        var response = await boss.DeleteAsync($"/api/ingredients/{s.EggId}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("出餐、進貨或損耗紀錄", await response.Content.ReadAsStringAsync());
    }

    // ==================== 每日營運快報 ====================

    [Fact]
    public async Task 每日營運快報_依台灣時間切日()
    {
        var s = await SetUpAsync();
        // UTC 11/30 23:30 是台灣 12/1 早上 7:30；UTC 12/1 16:00 是台灣 12/2 00:00
        await AddServeRecordAsync(s, "2026-11-30T23:30:00Z", quantity: 1);
        await AddServeRecordAsync(s, "2026-12-01T15:59:00Z", quantity: 2);
        await AddServeRecordAsync(s, "2026-12-01T16:00:00Z", quantity: 4);
        await AddServeRecordAsync(s, "2026-11-30T15:59:00Z", quantity: 8);   // 台灣 11/30，不在期間內

        var report = await GetAsync<DailySummaryDto>(s.Manager, "/api/reports/daily-summary?from=2026-12-01&to=2026-12-02");

        Assert.Equal([("2026-12-01", 3), ("2026-12-02", 4)], report.Days.Select(d => (d.Date, d.Servings)));
        Assert.Equal(7, report.Total.Servings);
    }

    [Fact]
    public async Task 每日營運快報_營業額成本率進貨金額_沒有營業的日子也列出_並和上週同一天比較()
    {
        var s = await SetUpAsync();
        await AddServeRecordAsync(s, "2026-11-24T04:00:00Z", quantity: 2);   // 上週二（台灣 11/24）：營業額 200
        await AddServeRecordAsync(s, "2026-12-01T04:00:00Z", quantity: 3);   // 本週二（台灣 12/1）：營業額 300、成本 90
        await AddReceiptAsync(s, "2026-12-01T02:00:00Z", s.RiceId, acceptedQty: 1000, unitCost: 0.1m);   // 進貨 100 元

        var report = await GetAsync<DailySummaryDto>(s.Manager, "/api/reports/daily-summary?from=2026-12-01&to=2026-12-02");

        var tuesday = report.Days[0];
        Assert.Equal((300m, 90m, 30.0m, 100m), (tuesday.Sales, tuesday.FoodCost, tuesday.FoodCostPercent, tuesday.PurchaseAmount));
        Assert.Equal((200m, 50.0m), (tuesday.LastWeekSales, tuesday.SalesChangePercent));   // 比上週同一天成長 50%

        var wednesday = report.Days[1];   // 沒有營業：數字為 0，成本率無法計算（null），不會除以 0
        Assert.Equal((0, 0m, (decimal?)null), (wednesday.Servings, wednesday.Sales, wednesday.FoodCostPercent));
        Assert.Null(wednesday.SalesChangePercent);   // 上週同一天也是 0：無法計算成長率
    }

    // ==================== 商品銷售排行 ====================

    [Fact]
    public async Task 商品銷售排行_依營業額排序_含成本率毛利與營業額占比()
    {
        var s = await SetUpAsync();
        await ServeAsync(s.Manager, s.FriedRiceId, 3);    // 300 元、成本 90
        await ServeAsync(s.Manager, s.EggSoupId, 2);      // 售價 50 → 100 元、成本 2 顆蛋 × 5 × 2 份 = 20

        var report = await GetAsync<List<ProductSalesDto>>(s.Manager, $"/api/reports/product-sales?from={TestStartDate}&to={Today}");

        Assert.Equal([s.FriedRiceId, s.EggSoupId], report.Select(r => r.ProductId));
        var friedRice = report[0];
        Assert.Equal((300m, 90m, 30.0m, 210m, 75.0m),
            (friedRice.Sales, friedRice.FoodCost, friedRice.FoodCostPercent, friedRice.GrossProfit, friedRice.SalesSharePercent));
        Assert.Equal(25.0m, report[1].SalesSharePercent);
    }

    // ==================== 食材消耗 ====================

    [Fact]
    public async Task 食材消耗_理論用量_進貨量_理論成本()
    {
        var s = await SetUpAsync();
        await ServeAsync(s.Manager, s.FriedRiceId, 2);   // 白飯 400g、蛋 4 顆
        await ServeAsync(s.Manager, s.EggSoupId, 1);     // 蛋 2 顆
        await ReceiveViaApiAsync(s, s.RiceId, 3000);

        var report = await GetAsync<List<ConsumptionDto>>(s.Manager, $"/api/reports/consumption?from={TestStartDate}&to={Today}");

        var rice = report.Single(r => r.IngredientId == s.RiceId);
        var egg = report.Single(r => r.IngredientId == s.EggId);
        Assert.Equal((400m, 3000m, 40m), (rice.TheoreticalUsage, rice.ReceivedQty, rice.TheoreticalCost));   // 400g × 0.1
        Assert.Equal((6m, 0m, 30m), (egg.TheoreticalUsage, egg.ReceivedQty, egg.TheoreticalCost));           // 6 顆 × 5
        Assert.Equal(s.RiceId, report[0].IngredientId);   // 依理論成本排序：成本最高的食材（白飯 40 元）在最前面
    }

    [Fact]
    public async Task 食材消耗的理論成本用異動當時的單價_與商品銷售排行的食材成本一致()
    {
        var s = await SetUpAsync();
        await ServeAsync(s.Manager, s.FriedRiceId, 2);   // 白飯 400g（當時每公克 0.1 元）、蛋 4 顆（當時每顆 5 元）
        await SetUnitCostAsync(s.RiceId, 1m);             // 之後總部把白飯調漲 10 倍

        var consumption = await GetAsync<List<ConsumptionDto>>(s.Manager, $"/api/reports/consumption?from={TestStartDate}&to={Today}");
        var sales = await GetAsync<List<ProductSalesDto>>(s.Manager, $"/api/reports/product-sales?from={TestStartDate}&to={Today}");

        Assert.Equal(40m, consumption.Single(r => r.IngredientId == s.RiceId).TheoreticalCost);   // 仍是 400g × 0.1
        Assert.Equal(sales.Sum(r => r.FoodCost), consumption.Sum(r => r.TheoreticalCost));        // 兩份報表的成本對得起來
    }

    [Fact]
    public async Task 期初庫存與手動調整都留下異動紀錄_消耗報表的進貨減用量加調整等於庫存變化()
    {
        var s = await SetUpAsync();   // 白飯建立時的期初庫存 10000g（建立時也留下一筆調整紀錄）
        await ServeAsync(s.Manager, s.FriedRiceId, 1);   // 白飯用掉 200g：10000 → 9800
        // 盤點發現短少 300g，店長手動把庫存改成 9500
        var rice = await s.Manager.GetFromJsonAsync<IngredientDto>($"/api/ingredients/{s.RiceId}");
        var adjust = await s.Manager.PutAsJsonAsync($"/api/ingredients/{s.RiceId}",
            new { name = rice!.Name, unit = rice.Unit, stock = 9500m, safetyStock = 1000m, rowVersion = rice.RowVersion });
        Assert.Equal(HttpStatusCode.OK, adjust.StatusCode);

        var row = (await GetAsync<List<ConsumptionDto>>(s.Manager, $"/api/reports/consumption?from={TestStartDate}&to={Today}"))
            .Single(r => r.IngredientId == s.RiceId);

        Assert.Equal((200m, 0m, 9700m), (row.TheoreticalUsage, row.ReceivedQty, row.AdjustedQty));   // 調整＝期初 10000 − 盤點短少 300
        Assert.Equal(9500m - 0m, row.ReceivedQty - row.TheoreticalUsage + row.AdjustedQty);         // 期間內從 0 變成 9500：帳對得起來
    }

    // ==================== 低庫存清單 ====================

    [Fact]
    public async Task 低庫存清單_員工也看得到_只列出低於安全庫存的食材_附上建議叫貨量()
    {
        var s = await SetUpAsync();
        var staff = await api.CreateClientAsAsync(await TestStores.CreateStaffAsync(db, s.StoreId));
        // 蛋：庫存 100、安全庫存 200、最大庫存量 500 → 低於安全庫存；白飯：庫存 10000、安全庫存 1000 → 不列出
        await SetStockLevelsAsync(s.EggId, stock: 100, safetyStock: 200, maxStockQty: 500);

        var report = await GetAsync<List<LowStockDto>>(staff, "/api/reports/low-stock");

        var egg = Assert.Single(report);
        Assert.Equal((s.EggId, 100m, 200m, 400m), (egg.IngredientId, egg.Stock, egg.SafetyStock, egg.SuggestedOrderQty));
    }

    [Fact]
    public async Task 食材超過2100項的門市_低庫存清單與食材列表都能查詢()
    {
        // 大型連鎖的情境：SQL Server 一個查詢最多 2100 個參數，而標準量的計算會把所有食材的 Id 傳進查詢（ids.Contains）。
        // PR 2-7 Code Review 擔心這裡會超過上限；實測 EF Core 10 預設把整份清單包成一個 JSON 參數（OPENJSON），
        // 刻意改成「每個 Id 一個參數」的模式也照樣成功，所以沒有這個問題。這個測試確認 2200 項食材時整條流程正常
        var s = await SetUpAsync();
        await using (var ctx = db.CreateContext())
            await ctx.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO Ingredients (StoreId, Name, Unit, Stock, SafetyStock, MinOrderQty, EnforceMinOrderQty, UnitCost, MaxStockQty)
                SELECT {s.StoreId}, CONCAT(N'大量食材-', n), N'g', 0, 1, 0, 0, 0, 0
                FROM (SELECT TOP 2200 ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n FROM sys.all_objects a CROSS JOIN sys.all_objects b) x
                """);

        try
        {
            var lowStock = await GetAsync<List<LowStockDto>>(s.Manager, "/api/reports/low-stock");
            var ingredients = await GetAsync<List<InventoryApi.Dtos.IngredientResponse>>(s.Manager, "/api/ingredients");

            // 兩支 API 都要回傳全部 2200 項（不是查詢成功但被截斷）
            Assert.Equal(2200, lowStock.Count(r => r.Name.StartsWith("大量食材-")));   // 庫存 0 低於安全庫存 1
            Assert.Equal(2200, ingredients.Count(i => i.Name.StartsWith("大量食材-")));
        }
        finally
        {
            // 測試資料庫由所有測試共用：刪掉這 2200 項，避免拖慢之後「老闆看全部門市」的測試
            await using var ctx = db.CreateContext();
            await ctx.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM Ingredients WHERE StoreId = {s.StoreId} AND Name LIKE N'大量食材-%'");
        }
    }

    // ==================== 權限與門市範圍 ====================

    [Fact]
    public async Task 員工不能看營運報表_只能看低庫存清單()
    {
        var s = await SetUpAsync();
        var staff = await api.CreateClientAsAsync(await TestStores.CreateStaffAsync(db, s.StoreId));

        foreach (var path in new[] { "daily-summary", "product-sales", "consumption" })
        {
            var response = await staff.GetAsync($"/api/reports/{path}?from={TestStartDate}&to={Today}");
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task 店長只看得到自己門市_老闆可以指定門市或看全部門市的合計()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        await ServeAsync(a.Manager, a.FriedRiceId, 1);   // A 店 100 元
        await ServeAsync(b.Manager, b.FriedRiceId, 2);   // B 店 200 元
        var boss = await api.CreateClientAsAsync("boss");
        var query = $"from={TestStartDate}&to={Today}";

        // 店長帶別家店的 storeId：忽略，一律只看自己門市
        var managerA = await GetAsync<DailySummaryDto>(a.Manager, $"/api/reports/daily-summary?{query}&storeId={b.StoreId}");
        var bossB = await GetAsync<DailySummaryDto>(boss, $"/api/reports/daily-summary?{query}&storeId={b.StoreId}");
        var bossAll = await GetAsync<DailySummaryDto>(boss, $"/api/reports/daily-summary?{query}");
        var missingStore = await boss.GetAsync($"/api/reports/daily-summary?{query}&storeId=999999");

        Assert.Equal(100m, managerA.Total.Sales);
        Assert.Equal(200m, bossB.Total.Sales);
        Assert.True(bossAll.Total.Sales >= 300m);   // 全部門市（含其他測試的資料）
        Assert.Equal(HttpStatusCode.BadRequest, missingStore.StatusCode);
    }

    [Fact]
    public async Task 報表期間不合理時回400()
    {
        var s = await SetUpAsync();

        var reversed = await s.Manager.GetAsync("/api/reports/daily-summary?from=2026-12-02&to=2026-12-01");
        var tooLong = await s.Manager.GetAsync("/api/reports/daily-summary?from=2025-01-01&to=2026-12-01");   // 超過 366 天
        var missing = await s.Manager.GetAsync("/api/reports/daily-summary?from=2026-12-01");
        // 極端的日期：換算 UTC、往前推 7 天時會超出日期範圍，要回 400 而不是 500
        var tooEarly = await s.Manager.GetAsync("/api/reports/daily-summary?from=0001-01-03&to=0001-01-05");
        var tooLate = await s.Manager.GetAsync("/api/reports/product-sales?from=9999-12-30&to=9999-12-31");

        Assert.All(new[] { reversed, tooLong, missing, tooEarly, tooLate }, r => Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode));
    }

    // ---------- 測試輔助 ----------

    private record DayDto(string Date, int Servings, decimal Sales, decimal FoodCost, decimal? FoodCostPercent,
        decimal PurchaseAmount, decimal LastWeekSales, decimal? SalesChangePercent);
    private record TotalDto(int Servings, decimal Sales, decimal FoodCost, decimal? FoodCostPercent, decimal PurchaseAmount);
    private record DailySummaryDto(List<DayDto> Days, TotalDto Total);
    private record ProductSalesDto(int ProductId, string Name, int Servings, decimal Sales, decimal FoodCost,
        decimal? FoodCostPercent, decimal GrossProfit, decimal? SalesSharePercent);
    private record ConsumptionDto(int IngredientId, string Name, string Unit, decimal TheoreticalUsage, decimal ReceivedQty,
        decimal AdjustedQty, decimal TheoreticalCost);
    private record IngredientDto(int Id, string Name, string Unit, string RowVersion);
    private record LowStockDto(int IngredientId, int StoreId, string Name, decimal Stock, decimal SafetyStock,
        decimal? SuggestedOrderQty);
    private record IdDto(int Id);
    private record OrderDto(int Id, string RowVersion);

    private record Setup(int StoreId, HttpClient Manager, int RiceId, int EggId, int FriedRiceId, int EggSoupId);

    /// <summary>台灣今天的日期（出餐 API 寫入的時間是現在）</summary>
    private static string Today => Services.TaipeiCalendar.ToTaipeiDate(DateTime.UtcNow).ToString("yyyy-MM-dd");

    /// <summary>
    /// 測試開始時的台灣日期（xUnit 每個測試都會建立新的測試類別）。查詢「開始日期～現在」：
    /// 測試剛好跨過午夜時，期間仍包含測試中寫入的出餐，不會偶爾失敗
    /// </summary>
    private readonly string TestStartDate = Today;

    /// <summary>
    /// 建立測試門市與店長；白飯（每公克 0.1 元、庫存 10000g、安全庫存 1000g）、蛋（每顆 5 元、庫存 1000 顆）；
    /// 店限定商品：蛋炒飯（售價 100、白飯 200g＋蛋 2 顆＝成本 30）、蛋花湯（售價 50、蛋 2 顆＝成本 10）
    /// </summary>
    private async Task<Setup> SetUpAsync()
    {
        var (storeId, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var boss = await api.CreateClientAsAsync("boss");
        var manager = await api.CreateClientAsAsync(managerName);
        var rice = await CreateIngredientAsync(boss, storeId, "白飯", "g", stock: 10000, safetyStock: 1000, unitCost: 0.1m);
        var egg = await CreateIngredientAsync(boss, storeId, "蛋", "顆", stock: 1000, safetyStock: 0, unitCost: 5m);
        var friedRice = await CreateProductAsync(manager, "蛋炒飯", 100m, (rice, 200), (egg, 2));
        var eggSoup = await CreateProductAsync(manager, "蛋花湯", 50m, (egg, 2));
        return new Setup(storeId, manager, rice, egg, friedRice, eggSoup);
    }

    private static async Task<int> CreateIngredientAsync(HttpClient boss, int storeId, string name, string unit,
        decimal stock, decimal safetyStock, decimal unitCost)
    {
        var response = await boss.PostAsJsonAsync("/api/ingredients",
            new { name = $"{name}-{Guid.NewGuid():N}"[..20], unit, stock, safetyStock, unitCost, storeId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<IdDto>())!.Id;
    }

    private static async Task<int> CreateProductAsync(HttpClient manager, string name, decimal price,
        params (int IngredientId, decimal Quantity)[] recipe)
    {
        var response = await manager.PostAsJsonAsync("/api/products", new
        {
            name = $"{name}-{Guid.NewGuid():N}"[..20], price,
            recipe = recipe.Select(r => new { ingredientId = r.IngredientId, quantity = r.Quantity }),
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<IdDto>())!.Id;
    }

    private static async Task ServeAsync(HttpClient client, int productId, int quantity)
    {
        var response = await client.PostAsJsonAsync($"/api/products/{productId}/serve", new { quantity });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>直接寫入指定時間的出餐紀錄（蛋炒飯：售價 100、每份成本 30），用來測試日期切分</summary>
    private async Task AddServeRecordAsync(Setup s, string utc, int quantity)
    {
        await using var ctx = db.CreateContext();
        ctx.ServeRecords.Add(new ServeRecord
        {
            StoreId = s.StoreId, ProductId = s.FriedRiceId, Quantity = quantity, UnitPrice = 100m, UnitCost = 30m,
            CreatedAt = DateTime.Parse(utc, null, System.Globalization.DateTimeStyles.AdjustToUniversal),
        });
        await ctx.SaveChangesAsync();
    }

    /// <summary>直接寫入指定時間的收貨紀錄（含一張已到齊的叫貨單），用來測試進貨金額的日期切分</summary>
    private async Task AddReceiptAsync(Setup s, string utc, int ingredientId, decimal acceptedQty, decimal unitCost)
    {
        var at = DateTime.Parse(utc, null, System.Globalization.DateTimeStyles.AdjustToUniversal);
        await using var ctx = db.CreateContext();
        var managerId = await ctx.Users.Where(u => u.StoreId == s.StoreId).Select(u => u.Id).FirstAsync();
        var order = new PurchaseOrder
        {
            StoreId = s.StoreId, Status = PurchaseOrderStatus.Received, CreatedByUserId = managerId,
            CreatedAt = at, SubmittedAt = at, ApprovalReason = "測試",
            Lines = [new PurchaseOrderLine { IngredientId = ingredientId, OrderedQty = acceptedQty, ReceivedQty = acceptedQty, UnitCost = unitCost }],
        };
        ctx.PurchaseOrders.Add(order);
        await ctx.SaveChangesAsync();
        ctx.GoodsReceipts.Add(new GoodsReceipt
        {
            PurchaseOrderId = order.Id, StoreId = s.StoreId, ReceivedByUserId = managerId, ReceivedAt = at,
            Lines = [new GoodsReceiptLine { IngredientId = ingredientId, AcceptedQty = acceptedQty }],
        });
        await ctx.SaveChangesAsync();
    }

    /// <summary>透過 API 叫貨、老闆核准、店長收貨（收貨時間是現在）</summary>
    private async Task ReceiveViaApiAsync(Setup s, int ingredientId, decimal quantity)
    {
        var boss = await api.CreateClientAsAsync("boss");
        var order = await (await s.Manager.PostAsJsonAsync("/api/purchase-orders",
            new { lines = new[] { new { ingredientId, quantity } } })).Content.ReadFromJsonAsync<OrderDto>();
        var approved = await (await boss.PostAsJsonAsync($"/api/purchase-orders/{order!.Id}/approve",
            new { rowVersion = order.RowVersion })).Content.ReadFromJsonAsync<OrderDto>();
        var receipt = await s.Manager.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/receipts",
            new { rowVersion = approved!.RowVersion, lines = new[] { new { ingredientId, acceptedQty = quantity } } });
        Assert.Equal(HttpStatusCode.Created, receipt.StatusCode);
    }

    private async Task SetUnitCostAsync(int ingredientId, decimal unitCost)
    {
        await using var ctx = db.CreateContext();
        await ctx.Ingredients.Where(i => i.Id == ingredientId).ExecuteUpdateAsync(x => x.SetProperty(i => i.UnitCost, unitCost));
    }

    private async Task SetStockLevelsAsync(int ingredientId, decimal stock, decimal safetyStock, decimal maxStockQty)
    {
        await using var ctx = db.CreateContext();
        await ctx.Ingredients.Where(i => i.Id == ingredientId).ExecuteUpdateAsync(x => x
            .SetProperty(i => i.Stock, stock).SetProperty(i => i.SafetyStock, safetyStock).SetProperty(i => i.MaxStockQty, maxStockQty));
    }

    private static async Task<T> GetAsync<T>(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url} → {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }
}
