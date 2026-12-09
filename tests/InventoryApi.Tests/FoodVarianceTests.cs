using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Tests;

/// <summary>
/// 實際 vs 理論食材差異與期間結算（PR 2-12，設計文件 3.9 節）。
/// </summary>
/// <remarks>
/// 每個測試建立自己的門市：高麗菜 5000g、單價 0.05；豬肉 2000g、單價 0.3；商品售價 100（高麗菜 300g、豬肉 100g，成本 45）。
/// 結算要用「已經結束的期間」：用上個月與上上個月（測試建立的資料都在這個月，過去的月份沒有異動）。
/// </remarks>
[Collection(DatabaseCollection.Name)]
public class FoodVarianceTests(DatabaseFixture db, ApiFactory api)
{
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
    private static DateOnly MonthStart => new(Today.Year, Today.Month, 1);

    [Fact]
    public async Task 差異報表拆成理論_損耗_無法解釋三欄_數量對得起來()
    {
        var s = await SetUpAsync();
        await ServeAsync(s);                                                    // 理論：高麗菜 300、豬肉 100（成本 45）
        await WasteAsync(s.Manager, s.Cabbage, 50m);                            // 損耗：高麗菜 50（2.5 元）
        await CountAndConfirmAsync(s, (s.Cabbage, 4550m), (s.Pork, 1900m));     // 盤點：高麗菜系統 4650 → 短少 100（5 元）

        var report = await ReportAsync(s.Manager, MonthStart, Today);

        Assert.Equal((100m, 45m, 2.5m, 5m, 52.5m), (D(report, "sales"), D(report, "theoreticalCost"), D(report, "wasteCost"),
            D(report, "unexplainedCost"), D(report, "actualCost")));
        Assert.Equal((45m, 52.5m, 7.5m), (D(report, "theoreticalFoodCostPercent"), D(report, "actualFoodCostPercent"), D(report, "variancePercent")));
        var cabbage = Row(report, s.Cabbage);
        Assert.Equal((300m, 50m, 100m, 450m), (D(cabbage, "theoreticalQty"), D(cabbage, "wasteQty"), D(cabbage, "unexplainedQty"), D(cabbage, "actualQty")));
        // 實際用量 ＝ 期初 ＋ 進貨 ＋ 手動調整 − 期末（食材這個月才建立：期初 0、期初庫存記成調整 5000）
        Assert.Equal(D(cabbage, "actualQty"), D(cabbage, "openingQty") + D(cabbage, "purchasedQty") + D(cabbage, "adjustedQty") - D(cabbage, "closingQty"));
        Assert.Equal(4550m, D(cabbage, "closingQty"));
        Assert.False(report.GetProperty("varianceAlert").GetBoolean());   // 單店預設不設提醒
    }

    [Fact]
    public async Task 差異超過提醒門檻時標示()
    {
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("/api/settings", new { foodVarianceAlertPercent = 2.0m })).StatusCode);
            await ServeAsync(s);
            await WasteAsync(s.Manager, s.Cabbage, 50m);   // 差異 2.5 / 100 ＝ 2.5% ＞ 2%
            var report = await ReportAsync(s.Manager, MonthStart, Today);
            Assert.True(report.GetProperty("varianceAlert").GetBoolean());
            Assert.Equal(2.0m, D(report, "varianceAlertPercent"));
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 權限_員工不能看_老闆要指定門市_店長只看自己門市()
    {
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        var url = $"/api/reports/food-variance?from={MonthStart:yyyy-MM-dd}&to={Today:yyyy-MM-dd}";

        Assert.Equal(HttpStatusCode.Forbidden, (await s.Staff.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await boss.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await boss.GetAsync(url + $"&storeId={s.StoreId}")).StatusCode);
        var managerView = await s.Manager.GetFromJsonAsync<JsonElement>(url + "&storeId=1");   // 指定他店也只回自己門市
        Assert.Equal(s.StoreId, managerView.GetProperty("storeId").GetInt32());
    }

    [Fact]
    public async Task 結算後數字固定_之後補登的資料不改變已結算的期間()
    {
        var s = await SetUpAsync();
        var lastMonth = MonthStart.AddMonths(-1);
        var closed = await s.Manager.PostAsJsonAsync("/api/period-closings", new { periodStart = lastMonth });
        Assert.True(closed.IsSuccessStatusCode, await closed.Content.ReadAsStringAsync());
        var frozen = await closed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.NotEqual(JsonValueKind.Null, frozen.GetProperty("closed").ValueKind);

        // 之後有一筆日期落在上個月的出餐紀錄寫進來（例如補登）：已結算的報表不變
        await using (var ctx = db.CreateContext())
        {
            var productId = s.Product;
            ctx.ServeRecords.Add(new Models.ServeRecord
            {
                StoreId = s.StoreId, ProductId = productId, Quantity = 3, UnitPrice = 100m, UnitCost = 45m,
                CreatedAt = DateTime.SpecifyKind(lastMonth.AddDays(10).ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc),
            });
            await ctx.SaveChangesAsync();
        }
        var again = await ReportAsync(s.Manager, lastMonth, MonthStart.AddDays(-1));
        Assert.Equal(D(frozen, "sales"), D(again, "sales"));
        Assert.NotEqual(JsonValueKind.Null, again.GetProperty("closed").ValueKind);

        // 同一期不能再結算；清單看得到
        Assert.Equal(HttpStatusCode.Conflict, (await s.Manager.PostAsJsonAsync("/api/period-closings", new { periodStart = lastMonth })).StatusCode);
        var list = await s.Manager.GetFromJsonAsync<JsonElement>("/api/period-closings");
        Assert.Contains(list.EnumerateArray(), c => c.GetProperty("periodStart").GetString() == lastMonth.ToString("yyyy-MM-dd"));
    }

    [Fact]
    public async Task 還沒結束的期間_不是期間第一天_有進行中的盤點_都不能結算()
    {
        var s = await SetUpAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await s.Manager.PostAsJsonAsync("/api/period-closings", new { periodStart = MonthStart })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Manager.PostAsJsonAsync("/api/period-closings", new { periodStart = MonthStart.AddMonths(-1).AddDays(3) })).StatusCode);

        var count = await s.Manager.PostAsJsonAsync("/api/inventory-counts", new { });
        Assert.Equal(HttpStatusCode.Created, count.StatusCode);
        var blocked = await s.Manager.PostAsJsonAsync("/api/period-closings", new { periodStart = MonthStart.AddMonths(-1) });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blocked.StatusCode);
        Assert.Contains("進行中的盤點", (await blocked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
    }

    [Fact]
    public async Task 設定要求期末全盤時_沒有全盤不能結算_有全盤就可以()
    {
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        var period = MonthStart.AddMonths(-2);
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("/api/settings", new { requireFullCountToClose = true })).StatusCode);
            var refused = await s.Manager.PostAsJsonAsync("/api/period-closings", new { periodStart = period });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            Assert.Contains("期末全盤", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());

            // 完成一次全盤，把開始時間改到那一期的最後一週（模擬當時有在期末全盤）
            var countId = await CountAndConfirmAsync(s, (s.Cabbage, 5000m), (s.Pork, 2000m));
            await using (var ctx = db.CreateContext())
            {
                var periodEnd = period.AddMonths(1).AddDays(-1);
                var startedAt = DateTime.SpecifyKind(periodEnd.AddDays(-2).ToDateTime(new TimeOnly(2, 0)), DateTimeKind.Utc);
                await ctx.InventoryCounts.Where(c => c.Id == countId).ExecuteUpdateAsync(x => x.SetProperty(c => c.StartedAt, startedAt));
            }
            var ok = await s.Manager.PostAsJsonAsync("/api/period-closings", new { periodStart = period });
            Assert.True(ok.IsSuccessStatusCode, await ok.Content.ReadAsStringAsync());
            Assert.True((await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("hasClosingFullCount").GetBoolean());
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 規模的建議值_中型與連鎖提醒2百分比_連鎖要期末全盤()
    {
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            foreach (var (scale, alert, requireCount) in new[] { ("SingleStore", 0m, false), ("MultiStore", 2.0m, false), ("Chain", 2.0m, true) })
            {
                var applied = await (await boss.PostAsJsonAsync("/api/settings/preset", new { scale, businessType = "FullService" }))
                    .Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal((alert, requireCount), (D(applied, "foodVarianceAlertPercent"), applied.GetProperty("requireFullCountToClose").GetBoolean()));
            }
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    // ---------- 測試輔助 ----------

    private record Setup(int StoreId, HttpClient Manager, HttpClient Staff, int Cabbage, int Pork, int Product);

    private async Task<Setup> SetUpAsync()
    {
        var (storeId, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var staffName = await TestStores.CreateStaffAsync(db, storeId);
        var boss = await api.CreateClientAsAsync("boss");
        var manager = await api.CreateClientAsAsync(managerName);
        var cabbage = await CreateIngredientAsync(boss, storeId, "高麗菜", 5000m, 0.05m);
        var pork = await CreateIngredientAsync(boss, storeId, "豬肉", 2000m, 0.3m);
        var product = await manager.PostAsJsonAsync("/api/products", new
        {
            name = $"炒高麗菜-{Guid.NewGuid():N}"[..20], price = 100m,
            recipe = new[] { new { ingredientId = cabbage, quantity = 300m }, new { ingredientId = pork, quantity = 100m } },
        });
        Assert.Equal(HttpStatusCode.Created, product.StatusCode);
        return new Setup(storeId, manager, await api.CreateClientAsAsync(staffName), cabbage, pork,
            (await product.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32());
    }

    private static async Task<int> CreateIngredientAsync(HttpClient boss, int storeId, string name, decimal stock, decimal unitCost)
    {
        var response = await boss.PostAsJsonAsync("/api/ingredients",
            new { name = $"{name}-{Guid.NewGuid():N}"[..20], unit = "g", stock, safetyStock = 0, unitCost, storeId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    private static async Task ServeAsync(Setup s) =>
        Assert.True((await s.Staff.PostAsJsonAsync($"/api/products/{s.Product}/serve", new { quantity = 1 })).IsSuccessStatusCode);

    private static async Task WasteAsync(HttpClient client, int ingredientId, decimal quantity) =>
        Assert.True((await client.PostAsJsonAsync("/api/waste",
            new { lines = new[] { new { ingredientId, quantity, reason = "Expired" } } })).IsSuccessStatusCode);

    private static async Task<int> CountAndConfirmAsync(Setup s, params (int IngredientId, decimal Qty)[] lines)
    {
        var started = await s.Manager.PostAsJsonAsync("/api/inventory-counts", new { });
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var id = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        Assert.True((await s.Staff.PutAsJsonAsync($"/api/inventory-counts/{id}/lines",
            new { lines = lines.Select(l => new { ingredientId = l.IngredientId, countedQty = l.Qty }) })).IsSuccessStatusCode);
        Assert.True((await s.Staff.PostAsJsonAsync($"/api/inventory-counts/{id}/submit", new { })).IsSuccessStatusCode);
        var review = await s.Manager.GetFromJsonAsync<JsonElement>($"/api/inventory-counts/{id}");
        var confirmed = await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{id}/confirm", new { rowVersion = review.GetProperty("rowVersion").GetString() });
        Assert.True(confirmed.IsSuccessStatusCode, await confirmed.Content.ReadAsStringAsync());
        return id;
    }

    private static async Task<JsonElement> ReportAsync(HttpClient client, DateOnly from, DateOnly to) =>
        await client.GetFromJsonAsync<JsonElement>($"/api/reports/food-variance?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}");

    private static JsonElement Row(JsonElement report, int ingredientId) =>
        report.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("ingredientId").GetInt32() == ingredientId);

    private static decimal D(JsonElement e, string name) => e.GetProperty(name).GetDecimal();

    private static async Task RestoreDefaultsAsync(HttpClient boss)
    {
        Assert.Equal(HttpStatusCode.OK, (await boss.PostAsJsonAsync("/api/settings/preset", new { scale = "SingleStore", businessType = "FullService" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("/api/settings", new { reportingPeriod = "CalendarMonth" })).StatusCode);
    }
}
