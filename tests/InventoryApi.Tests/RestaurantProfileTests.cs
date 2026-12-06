using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace InventoryApi.Tests;

/// <summary>
/// 餐廳規模與業態設定（PR 2-9，設計文件 3.9 節）：選擇規模與業態帶入預設值，每一項仍可以個別調整；報表期間。
/// </summary>
/// <remarks>
/// 系統設定只有一筆、所有測試共用：每個會修改設定的測試都在 finally 套用回預設（單店・正餐），並確認還原成功。
/// </remarks>
[Collection(DatabaseCollection.Name)]
public class RestaurantProfileTests(ApiFactory api)
{
    [Fact]
    public async Task 預設是單店的正餐餐廳_自然月_目標值依正餐_沒有自訂項目()
    {
        var boss = await api.CreateClientAsAsync("boss");

        var settings = await GetSettingsAsync(boss);

        Assert.Equal("SingleStore", settings.GetProperty("scale").GetString());
        Assert.Equal("FullService", settings.GetProperty("businessType").GetString());
        Assert.True(settings.GetProperty("ownerCanCreatePurchaseOrders").GetBoolean());
        Assert.Equal("CalendarMonth", settings.GetProperty("reportingPeriod").GetString());
        Assert.Equal(30m, settings.GetProperty("targetFoodCostPercent").GetDecimal());
        Assert.Equal(30m, settings.GetProperty("targetLaborCostPercent").GetDecimal());
        Assert.Equal(60m, settings.GetProperty("targetPrimeCostPercent").GetDecimal());   // 主要成本＝食材＋人事
        Assert.Empty(settings.GetProperty("customizations").EnumerateArray());
    }

    [Fact]
    public async Task 套用大型連鎖與速食_帶入對應的預設值_老闆不再建單()
    {
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            var applied = await boss.PostAsJsonAsync("/api/settings/preset", new { scale = "Chain", businessType = "QuickService" });
            Assert.Equal(HttpStatusCode.OK, applied.StatusCode);

            var settings = await GetSettingsAsync(boss);
            Assert.Equal("Chain", settings.GetProperty("scale").GetString());
            Assert.Equal("QuickService", settings.GetProperty("businessType").GetString());
            Assert.False(settings.GetProperty("ownerCanCreatePurchaseOrders").GetBoolean());   // 連鎖：總部只定規則與核准
            Assert.Equal("CalendarMonth", settings.GetProperty("reportingPeriod").GetString());   // 台灣的月營收慣例
            Assert.Equal(29m, settings.GetProperty("targetFoodCostPercent").GetDecimal());
            Assert.Equal(27m, settings.GetProperty("targetLaborCostPercent").GetDecimal());
            Assert.Equal(56m, settings.GetProperty("targetPrimeCostPercent").GetDecimal());
            Assert.True(settings.GetProperty("requireSeparateCountConfirmer").GetBoolean());          // 盤點與確認分開（PR 2-11）
            Assert.Equal(2.0m, settings.GetProperty("countVarianceApprovalPercent").GetDecimal());   // 差異超過 2% 要老闆確認
            Assert.Empty(settings.GetProperty("customizations").EnumerateArray());

            // 權限清單跟著設定：老闆的叫貨、收貨權限消失
            var me = await boss.GetFromJsonAsync<JsonElement>("/api/auth/me");
            Assert.DoesNotContain("purchaseOrders.create", me.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()));
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 套用預設後個別調整_保留調整的值_並列出和建議值不同的項目()
    {
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            await boss.PostAsJsonAsync("/api/settings/preset", new { scale = "MultiStore", businessType = "Beverage" });

            var adjusted = await boss.PutAsJsonAsync("/api/settings", new { targetFoodCostPercent = 24.5m });
            Assert.Equal(HttpStatusCode.OK, adjusted.StatusCode);

            var settings = await GetSettingsAsync(boss);
            Assert.Equal(24.5m, settings.GetProperty("targetFoodCostPercent").GetDecimal());
            Assert.Equal(27m, settings.GetProperty("targetLaborCostPercent").GetDecimal());          // 沒送的值不變
            Assert.Equal(51.5m, settings.GetProperty("targetPrimeCostPercent").GetDecimal());
            Assert.Equal("MultiStore", settings.GetProperty("scale").GetString());                  // 規模與業態仍是原本選的
            Assert.Equal("Beverage", settings.GetProperty("businessType").GetString());
            Assert.Equal(["targetFoodCostPercent"],
                settings.GetProperty("customizations").EnumerateArray().Select(c => c.GetString()!).ToArray());
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 只有老闆能套用預設與修改設定_內容不合理回400()
    {
        var boss = await api.CreateClientAsAsync("boss");
        var manager = await api.CreateClientAsAsync("manager1");
        try
        {
            Assert.Equal(HttpStatusCode.Forbidden,
                (await manager.PostAsJsonAsync("/api/settings/preset", new { scale = "Chain", businessType = "QuickService" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest,
                (await boss.PostAsJsonAsync("/api/settings/preset", new { scale = "Huge", businessType = "QuickService" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest,
                (await boss.PostAsJsonAsync("/api/settings/preset", new { scale = "Chain" })).StatusCode);   // 業態必填
            Assert.Equal(HttpStatusCode.BadRequest, (await boss.PutAsJsonAsync("/api/settings", new { })).StatusCode);   // 至少一項
            Assert.Equal(HttpStatusCode.BadRequest,
                (await boss.PutAsJsonAsync("/api/settings", new { targetFoodCostPercent = 101 })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest,
                (await boss.PutAsJsonAsync("/api/settings", new { targetFoodCostPercent = 100.4m })).StatusCode);   // 不能四捨五入成 100 後通過
            Assert.Equal(HttpStatusCode.BadRequest,
                (await boss.PutAsJsonAsync("/api/settings", new { targetLaborCostPercent = -0.4m })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest,
                (await boss.PutAsJsonAsync("/api/settings", new { targetLaborCostPercent = 12.34m })).StatusCode);   // 小數一位
            Assert.Equal(HttpStatusCode.BadRequest,   // 起始日的年份範圍（日期運算在上下限附近會溢位）
                (await boss.PutAsJsonAsync("/api/settings", new { reportingPeriod = "FourWeekPeriods", periodAnchorDate = "0001-01-10" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest,   // 13 期一定要有起始日
                (await boss.PutAsJsonAsync("/api/settings", new { reportingPeriod = "FourWeekPeriods" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest,   // 主要成本＝食材＋人事，不能超過 100%
                (await boss.PutAsJsonAsync("/api/settings", new { targetFoodCostPercent = 80, targetLaborCostPercent = 70 })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest,   // 用合併後的值檢查：只送一項也一樣
                (await boss.PutAsJsonAsync("/api/settings", new { targetFoodCostPercent = 75 })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest,   // 自然月又送起始日是矛盾的要求，不能悄悄丟掉
                (await boss.PutAsJsonAsync("/api/settings", new { reportingPeriod = "CalendarMonth", periodAnchorDate = "2026-01-05" })).StatusCode);

            var settings = await GetSettingsAsync(boss);   // 被拒絕的請求都沒有改到設定
            Assert.Equal("SingleStore", settings.GetProperty("scale").GetString());
            Assert.Equal("CalendarMonth", settings.GetProperty("reportingPeriod").GetString());
            Assert.Equal(30m, settings.GetProperty("targetFoodCostPercent").GetDecimal());
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 報表期間_自然月_列出與查詢範圍重疊的每一個月()
    {
        var manager = await api.CreateClientAsAsync("manager1");

        var periods = await manager.GetFromJsonAsync<List<JsonElement>>("/api/reporting-periods?from=2026-01-15&to=2026-03-10");

        Assert.Equal(
            [("2026 年 1 月", "2026-01-01", "2026-01-31"), ("2026 年 2 月", "2026-02-01", "2026-02-28"), ("2026 年 3 月", "2026-03-01", "2026-03-31")],
            periods!.Select(p => (p.GetProperty("name").GetString(), p.GetProperty("start").GetString(), p.GetProperty("end").GetString())).ToArray());
    }

    [Fact]
    public async Task 報表期間_13期_從起始日起每28天一期_每13期一個年度()
    {
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            var set = await boss.PutAsJsonAsync("/api/settings", new { reportingPeriod = "FourWeekPeriods", periodAnchorDate = "2026-01-05" });
            Assert.Equal(HttpStatusCode.OK, set.StatusCode);

            var periods = await boss.GetFromJsonAsync<List<JsonElement>>("/api/reporting-periods?from=2026-01-05&to=2026-03-01");
            Assert.Equal(
                [("2026 年度第 1 期", "2026-01-05", "2026-02-01"), ("2026 年度第 2 期", "2026-02-02", "2026-03-01")],
                periods!.Select(p => (p.GetProperty("name").GetString(), p.GetProperty("start").GetString(), p.GetProperty("end").GetString())).ToArray());

            // 第 13 期結束後是下一個年度的第 1 期（364 天後）；起始日之前的日期屬於上一個年度
            var nextYear = (await boss.GetFromJsonAsync<List<JsonElement>>("/api/reporting-periods?from=2027-01-04&to=2027-01-04"))!;
            Assert.Equal(("2027 年度第 1 期", "2027-01-04", "2027-01-31"),
                (nextYear.Single().GetProperty("name").GetString(), nextYear.Single().GetProperty("start").GetString(), nextYear.Single().GetProperty("end").GetString()));
            var before = (await boss.GetFromJsonAsync<List<JsonElement>>("/api/reporting-periods?from=2026-01-04&to=2026-01-04"))!;
            Assert.Equal(("2025 年度第 13 期", "2025-12-08", "2026-01-04"),
                (before.Single().GetProperty("name").GetString(), before.Single().GetProperty("start").GetString(), before.Single().GetProperty("end").GetString()));

            var settings = await GetSettingsAsync(boss);   // 改用 13 期只算一項自訂（起始日屬於報表期間）
            Assert.Equal(["reportingPeriod"],
                settings.GetProperty("customizations").EnumerateArray().Select(c => c.GetString()!).ToArray());

            // 套用建議值不會重設報表期間（和規模、業態無關）
            await boss.PostAsJsonAsync("/api/settings/preset", new { scale = "Chain", businessType = "Buffet" });
            var afterPreset = await GetSettingsAsync(boss);
            Assert.Equal(("FourWeekPeriods", "2026-01-05", 38m),
                (afterPreset.GetProperty("reportingPeriod").GetString(), afterPreset.GetProperty("periodAnchorDate").GetString(),
                 afterPreset.GetProperty("targetFoodCostPercent").GetDecimal()));

            // 改回自然月：起始日一併清掉，不會一直被列為「已自訂」
            await boss.PutAsJsonAsync("/api/settings", new { reportingPeriod = "CalendarMonth" });
            var back = await GetSettingsAsync(boss);
            Assert.Equal(JsonValueKind.Null, back.GetProperty("periodAnchorDate").ValueKind);
            Assert.Empty(back.GetProperty("customizations").EnumerateArray());
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 先設好起始日再切換成13期_兩步都成功()
    {
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            var first = await boss.PutAsJsonAsync("/api/settings", new { periodAnchorDate = "2026-01-05" });   // 仍是自然月
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            var prepared = await GetSettingsAsync(boss);
            Assert.Equal("2026-01-05", prepared.GetProperty("periodAnchorDate").GetString());   // 送來的值有保留
            Assert.Equal(["periodAnchorDate"], prepared.GetProperty("customizations").EnumerateArray().Select(c => c.GetString()!).ToArray());

            var second = await boss.PutAsJsonAsync("/api/settings", new { reportingPeriod = "FourWeekPeriods" });
            Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 兩個矛盾的修改同時送出_不會出現500_設定一定是其中一種完整的結果()
    {
        // 起始日已經存好（仍是自然月）。A 改用 13 期（靠存好的起始日），B 明確改回自然月（會清掉起始日）。
        // 不排隊的話，A 驗證時看到起始日、B 先清掉起始日，A 只寫期間 → 違反 CHECK 約束 → 500。
        // 真的同時送出、重複 10 輪（機率性；確定性的驗證見 RaceConditionTests 的鎖定測試）
        var boss = await api.CreateClientAsAsync("boss");
        var other = await api.CreateClientAsAsync("boss");
        try
        {
            for (var round = 0; round < 10; round++)
            {
                await RestoreDefaultsAsync(boss);
                await boss.PutAsJsonAsync("/api/settings", new { periodAnchorDate = "2026-01-05" });

                var responses = await Task.WhenAll(
                    boss.PutAsJsonAsync("/api/settings", new { reportingPeriod = "FourWeekPeriods" }),
                    other.PutAsJsonAsync("/api/settings", new { reportingPeriod = "CalendarMonth" }));

                Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.BadRequest,
                    $"第 {round + 1} 輪：{(int)r.StatusCode}"));
                var final = await GetSettingsAsync(boss);
                Assert.True(final.GetProperty("reportingPeriod").GetString() == "CalendarMonth"
                            || final.GetProperty("periodAnchorDate").ValueKind != JsonValueKind.Null);
            }
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 報表期間_員工不能查_範圍不合理回400()
    {
        var staff = await api.CreateClientAsAsync("staff1");
        var manager = await api.CreateClientAsAsync("manager1");

        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync("/api/reporting-periods?from=2026-01-01&to=2026-01-31")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await manager.GetAsync("/api/reporting-periods?from=2026-03-01&to=2026-01-01")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await manager.GetAsync("/api/reporting-periods?from=2020-01-01&to=2026-01-01")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await manager.GetAsync("/api/reporting-periods")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await manager.GetAsync("/api/reporting-periods?from=9999-12-01&to=9999-12-31")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await manager.GetAsync("/api/reporting-periods?from=1999-12-01&to=2000-01-31")).StatusCode);
    }

    private static async Task<JsonElement> GetSettingsAsync(HttpClient client) =>
        await client.GetFromJsonAsync<JsonElement>("/api/settings");

    /// <summary>
    /// 回到預設（單店・正餐・自然月）：套用建議值不會重設報表期間，所以另外改回自然月。
    /// 其他測試都以預設設定為前提，還原失敗要在這裡就看出來
    /// </summary>
    private static async Task RestoreDefaultsAsync(HttpClient boss)
    {
        var restore = await boss.PostAsJsonAsync("/api/settings/preset", new { scale = "SingleStore", businessType = "FullService" });
        Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
        var period = await boss.PutAsJsonAsync("/api/settings", new { reportingPeriod = "CalendarMonth" });
        Assert.Equal(HttpStatusCode.OK, period.StatusCode);
    }
}
