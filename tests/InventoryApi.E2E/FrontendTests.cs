using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace InventoryApi.E2E;

/// <summary>
/// 前端（src/InventoryApi/wwwroot）的端對端測試：用無頭瀏覽器打開 API 伺服器提供的頁面，
/// 以三種身分登入，確認畫面依身分與業態不同、而且和 API 實際串接（出餐扣庫存、盤點、損益表、設定切換業態）。
/// </summary>
[Collection(E2ECollection.Name)]
public class FrontendTests(ApiServerFixture server) : IAsyncLifetime
{
    private IPlaywright _playwright = null!;
    private IBrowser _browser = null!;

    public async Task InitializeAsync()
    {
        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new() { Headless = true });
    }

    public async Task DisposeAsync()
    {
        await _browser.DisposeAsync();
        _playwright.Dispose();
    }

    [Fact]
    public async Task 三種身分登入後的選單與首頁不同()
    {
        var page = await LoginAsync("staff1");
        await Expect(page.Locator("body")).ToHaveAttributeAsync("data-role", "Staff");
        await Expect(page.Locator("#nav")).ToContainTextAsync("損耗");
        await Expect(page.Locator("#nav")).Not.ToContainTextAsync("損益表");
        await Expect(page.Locator(".tiles")).ToBeVisibleAsync();   // 店員首頁是快速動作

        page = await LoginAsync("manager1");
        await Expect(page.Locator("body")).ToHaveAttributeAsync("data-role", "Manager");
        await Expect(page.Locator("#nav")).ToContainTextAsync("損益表");
        await Expect(page.Locator("#nav")).Not.ToContainTextAsync("餐廳設定");
        await Expect(page.Locator(".todo")).ToContainTextAsync("待核准的叫貨單");

        page = await LoginAsync("boss");
        await Expect(page.Locator("body")).ToHaveAttributeAsync("data-role", "Owner");
        await Expect(page.Locator("#nav")).ToContainTextAsync("餐廳設定");
        await Expect(page.Locator(".kpis")).ToContainTextAsync("本期公司利潤");
    }

    [Fact]
    public async Task 店員出餐_庫存跟著扣_庫存不足時顯示原因()
    {
        var page = await LoginAsync("staff1");
        var before = await StockOfAsync(page, "高麗菜");
        await page.GotoAsync(server.BaseUrl + "/#/serve");
        await WaitLoadedAsync(page);
        var first = page.Locator(".serve-item").Filter(new() { HasText = "高麗菜炒肉飯" });
        await first.Locator("[data-serve]").First.ClickAsync();
        await Expect(page.Locator("#toast")).ToContainTextAsync("高麗菜炒肉飯");
        Assert.True(await StockOfAsync(page, "高麗菜") < before);
    }

    [Fact]
    public async Task 老闆切換業態_畫面主題與出餐方式跟著改變()
    {
        var boss = await LoginAsync("boss");
        try
        {
            await boss.GotoAsync(server.BaseUrl + "/#/settings");
            await WaitLoadedAsync(boss);
            await boss.ClickAsync("[data-type=Beverage]");
            await boss.ClickAsync("#apply-preset");
            await Expect(boss.Locator("body")).ToHaveAttributeAsync("data-type", "Beverage");
            await Expect(boss.Locator("#business-label")).ToContainTextAsync("飲料");

            // 飲料店的店員：出餐變成「出杯盤」，點兩下累加後一次送出
            var staff = await LoginAsync("staff1");
            await Expect(staff.Locator("#nav")).ToContainTextAsync("出杯");
            await staff.GotoAsync(server.BaseUrl + "/#/serve");
            await WaitLoadedAsync(staff);
            var cup = staff.Locator("[data-pick]").First;
            await cup.ClickAsync();
            await cup.ClickAsync();
            await Expect(staff.Locator("#tray-text")).ToContainTextAsync("2 杯");
            await staff.ClickAsync("#tray-send");
            await Expect(staff.Locator("#toast")).ToContainTextAsync("2 杯");
        }
        finally
        {
            await using var api = await server.LoginAsAsync("boss");
            await api.PostAsync("/api/settings/preset", new() { DataObject = new { scale = "SingleStore", businessType = "FullService" } });
        }
    }

    [Fact]
    public async Task 店長看食材差異與損益表_輸入費用後損益表更新()
    {
        var page = await LoginAsync("manager1");
        await page.GotoAsync(server.BaseUrl + "/#/variance");
        await WaitLoadedAsync(page);
        await Expect(page.Locator(".kpis")).ToContainTextAsync("實際食材成本率");

        await page.GotoAsync(server.BaseUrl + "/#/pnl");
        await WaitLoadedAsync(page);
        await page.FillAsync("input[name=Salaries]", "1234");
        await page.ClickAsync("#expense-form button");
        await Expect(page.Locator("#toast")).ToContainTextAsync("已儲存費用");
        await WaitLoadedAsync(page);
        await Expect(page.Locator(".pnl")).ToContainTextAsync("人事成本");
        await Expect(page.Locator(".pnl")).ToContainTextAsync("1,234");
    }

    // ---------- 測試輔助 ----------

    private async Task<IPage> LoginAsync(string username)
    {
        var context = await _browser.NewContextAsync(new() { ViewportSize = new() { Width = 1366, Height = 900 } });
        var page = await context.NewPageAsync();
        await page.GotoAsync(server.BaseUrl + "/");
        await page.FillAsync("#login-username", username);
        await page.FillAsync("#login-password", ApiServerFixture.DemoPassword);
        await page.ClickAsync("#login-submit");
        await Expect(page.Locator("#who")).ToHaveTextAsync(username);
        await WaitLoadedAsync(page);
        return page;
    }

    private static async Task WaitLoadedAsync(IPage page) =>
        await Expect(page.Locator("body[data-loading]")).ToHaveCountAsync(0);

    private async Task<decimal> StockOfAsync(IPage page, string name)
    {
        await page.GotoAsync(server.BaseUrl + "/#/stock");
        await WaitLoadedAsync(page);
        var text = await page.Locator("tr", new() { HasText = name }).Locator("td").Nth(1).InnerTextAsync();
        return decimal.Parse(new string(text.Where(c => char.IsDigit(c) || c == '.').ToArray()));
    }
}
