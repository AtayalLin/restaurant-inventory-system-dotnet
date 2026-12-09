using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace InventoryApi.Tests;

/// <summary>
/// 費用輸入與損益表（PR 2-13，設計文件 3.9 節）。用這個月當期間（測試的出餐都在這個月）。
/// 門市：一份商品售價 100、食材成本 45（高麗菜 300g × 0.05 ＋ 豬肉 100g × 0.3）。
/// </summary>
[Collection(DatabaseCollection.Name)]
public class ProfitAndLossTests(DatabaseFixture db, ApiFactory api)
{
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
    private static DateOnly MonthStart => new(Today.Year, Today.Month, 1);

    [Fact]
    public async Task 單店_沒有人事停在食材毛利_輸入人事後加上主要成本並和目標比較()
    {
        var s = await SetUpAsync();
        await ServeAsync(s, 2);   // 營業額 200、食材 90

        var before = await StorePnlAsync(s.Manager);
        Assert.Equal(["sales", "foodCost", "grossProfit"], Keys(before));
        Assert.Equal((200m, 90m, 110m), (Amount(before, "sales"), Amount(before, "foodCost"), Amount(before, "grossProfit")));
        Assert.True(Line(before, "foodCost").GetProperty("overTarget").GetBoolean());   // 45% ＞ 正餐目標 30%

        await SaveAsync(s.Manager, null, ("Salaries", 40m), ("Benefits", 8m));
        var after = await StorePnlAsync(s.Manager);
        Assert.Equal(["sales", "foodCost", "grossProfit", "labor", "primeCost"], Keys(after));
        Assert.Equal((48m, 138m, 69.0m), (Amount(after, "labor"), Amount(after, "primeCost"), Line(after, "primeCost").GetProperty("percentOfSales").GetDecimal()));
        Assert.True(Line(after, "primeCost").GetProperty("overTarget").GetBoolean());   // 69% ＞ 60%
    }

    [Fact]
    public async Task 中型_做到門市淨利_大型連鎖門市停在四牆利潤_公司層級扣總部費用()
    {
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            await ServeAsync(s, 10);   // 營業額 1000、食材 450
            await SaveAsync(s.Manager, null, ("Salaries", 200m), ("Utilities", 50m), ("Rent", 100m), ("Depreciation", 20m), ("Interest", 10m));

            Assert.Equal(HttpStatusCode.OK, (await boss.PostAsJsonAsync("/api/settings/preset", new { scale = "MultiStore", businessType = "FullService" })).StatusCode);
            var multi = await StorePnlAsync(s.Manager);
            Assert.Equal("OperatingProfit", multi.GetProperty("level").GetString());
            // 1000 − 450 − 200 − 50 ＝ 300（可控利潤）；− 100 ＝ 200（營業利益）；− 20 − 10 ＝ 170
            Assert.Equal((300m, 200m, 170m), (Amount(multi, "controllableProfit"), Amount(multi, "operatingProfit"), Amount(multi, "netProfit")));

            Assert.Equal(HttpStatusCode.OK, (await boss.PostAsJsonAsync("/api/settings/preset", new { scale = "Chain", businessType = "FullService" })).StatusCode);
            var chain = await StorePnlAsync(s.Manager);
            Assert.Equal("fourWallEbitda", Keys(chain).Last());
            Assert.Equal(200m, Amount(chain, "fourWallEbitda"));   // 不含折舊、利息與總部費用

            // 總部費用只能記在總部；公司損益＝各店四牆利潤合計 − 總部費用
            Assert.Equal(HttpStatusCode.BadRequest, (await boss.PutAsJsonAsync("/api/expenses", new
            {
                storeId = s.StoreId, periodStart = MonthStart, items = new[] { new { category = "HeadquartersOverhead", amount = 1m } },
            })).StatusCode);
            var hqBefore = await boss.GetFromJsonAsync<JsonElement>($"/api/expenses?periodStart={MonthStart:yyyy-MM-dd}");
            var oldHq = hqBefore.GetProperty("items")[0].GetProperty("amount").GetDecimal();
            await SaveAsync(boss, null, ("HeadquartersOverhead", 75m));
            try
            {
                var company = await boss.GetFromJsonAsync<JsonElement>($"/api/reports/profit-and-loss?periodStart={MonthStart:yyyy-MM-dd}");
                var fourWall = company.GetProperty("stores").EnumerateArray().Sum(st => Amount(st, "fourWallEbitda"));
                Assert.Equal(75m, company.GetProperty("headquartersOverhead").GetDecimal());
                Assert.Equal(fourWall - 75m, company.GetProperty("companyProfit").GetDecimal());
            }
            finally
            {
                await SaveAsync(boss, null, ("HeadquartersOverhead", oldHq));
            }
        }
        finally
        {
            Assert.Equal(HttpStatusCode.OK, (await boss.PostAsJsonAsync("/api/settings/preset", new { scale = "SingleStore", businessType = "FullService" })).StatusCode);
        }
    }

    [Fact]
    public async Task 費用_權限與輸入檢查_已結算的期間不能改()
    {
        var s = await SetUpAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Staff.GetAsync($"/api/expenses?periodStart={MonthStart:yyyy-MM-dd}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Staff.GetAsync($"/api/reports/profit-and-loss?periodStart={MonthStart:yyyy-MM-dd}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Manager.PutAsJsonAsync("/api/expenses", new
        {
            periodStart = MonthStart.AddDays(2), items = new[] { new { category = "Rent", amount = 1m } },
        })).StatusCode);   // 不是期間第一天
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Manager.PutAsJsonAsync("/api/expenses", new
        {
            periodStart = MonthStart, items = new[] { new { category = "Rent", amount = -1m } },
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Manager.PutAsJsonAsync("/api/expenses", new
        {
            periodStart = MonthStart, items = new[] { new { category = "Bogus", amount = 1m } },
        })).StatusCode);

        // 店長輸入後再改成 0＝清除；指定他店也只會寫到自己門市
        await SaveAsync(s.Manager, 1, ("Rent", 300m));
        var mine = await s.Manager.GetFromJsonAsync<JsonElement>($"/api/expenses?periodStart={MonthStart:yyyy-MM-dd}");
        Assert.Equal(s.StoreId, mine.GetProperty("storeId").GetInt32());
        Assert.Equal(300m, mine.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("category").GetString() == "Rent").GetProperty("amount").GetDecimal());

        // 結算上個月後，上個月的費用不能改
        var lastMonth = MonthStart.AddMonths(-1);
        Assert.True((await s.Manager.PostAsJsonAsync("/api/period-closings", new { periodStart = lastMonth })).IsSuccessStatusCode);
        var locked = await s.Manager.PutAsJsonAsync("/api/expenses", new { periodStart = lastMonth, items = new[] { new { category = "Rent", amount = 1m } } });
        Assert.Equal(HttpStatusCode.Conflict, locked.StatusCode);
    }

    // ---------- 測試輔助 ----------

    private record Setup(int StoreId, HttpClient Manager, HttpClient Staff, int Product);

    private async Task<Setup> SetUpAsync()
    {
        var (storeId, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var staffName = await TestStores.CreateStaffAsync(db, storeId);
        var boss = await api.CreateClientAsAsync("boss");
        var manager = await api.CreateClientAsAsync(managerName);
        async Task<int> Ingredient(string name, decimal stock, decimal cost)
        {
            var r = await boss.PostAsJsonAsync("/api/ingredients", new { name = $"{name}-{Guid.NewGuid():N}"[..20], unit = "g", stock, safetyStock = 0, unitCost = cost, storeId });
            return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        }
        var cabbage = await Ingredient("高麗菜", 50000m, 0.05m);
        var pork = await Ingredient("豬肉", 20000m, 0.3m);
        var product = await manager.PostAsJsonAsync("/api/products", new
        {
            name = $"炒高麗菜-{Guid.NewGuid():N}"[..20], price = 100m,
            recipe = new[] { new { ingredientId = cabbage, quantity = 300m }, new { ingredientId = pork, quantity = 100m } },
        });
        return new Setup(storeId, manager, await api.CreateClientAsAsync(staffName),
            (await product.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32());
    }

    private static async Task ServeAsync(Setup s, int quantity) =>
        Assert.True((await s.Staff.PostAsJsonAsync($"/api/products/{s.Product}/serve", new { quantity })).IsSuccessStatusCode);

    private static async Task SaveAsync(HttpClient client, int? storeId, params (string Category, decimal Amount)[] items)
    {
        var response = await client.PutAsJsonAsync("/api/expenses", new
        {
            storeId, periodStart = MonthStart, items = items.Select(i => new { category = i.Category, amount = i.Amount }),
        });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<JsonElement> StorePnlAsync(HttpClient manager) =>
        await manager.GetFromJsonAsync<JsonElement>($"/api/reports/profit-and-loss?periodStart={MonthStart:yyyy-MM-dd}");

    private static string[] Keys(JsonElement pnl) => pnl.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("key").GetString()!).ToArray();
    private static JsonElement Line(JsonElement pnl, string key) => pnl.GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("key").GetString() == key);
    private static decimal Amount(JsonElement pnl, string key) => Line(pnl, key).GetProperty("amount").GetDecimal();
}
