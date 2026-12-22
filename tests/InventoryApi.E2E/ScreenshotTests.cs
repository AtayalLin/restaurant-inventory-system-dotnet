using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace InventoryApi.E2E;

/// <summary>只在設定 E2E_SCREENSHOTS=1 時執行：產生 docs/images 的畫面截圖（README 與前端說明文件使用）</summary>
public sealed class ScreenshotFactAttribute : FactAttribute
{
    public ScreenshotFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("E2E_SCREENSHOTS") != "1")
            Skip = "畫面截圖：設定環境變數 E2E_SCREENSHOTS=1 才會執行";
    }
}

/// <summary>
/// 產生各身分、各業態的畫面截圖。先出餐、損耗、輸入費用，讓畫面上有資料；結束時把系統設定改回預設
/// </summary>
[Collection(E2ECollection.Name)]
public class ScreenshotTests(ApiServerFixture server)
{
    [ScreenshotFact]
    public async Task 產生各身分與各業態的畫面截圖()
    {
        var output = Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR")
                     ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../docs/images"));
        Directory.CreateDirectory(output);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
        await using var boss = await server.LoginAsAsync("boss");
        await using var staffApi = await server.LoginAsAsync("staff1");
        await using var manager = await server.LoginAsAsync("manager1");

        // 準備一些資料：出餐、損耗、費用
        await staffApi.PostAsync("/api/products/1/serve", new() { DataObject = new { quantity = 3 } });
        await staffApi.PostAsync("/api/waste", new() { DataObject = new { lines = new[] { new { ingredientId = 1, quantity = 150, reason = "Expired" } } } });
        var periodStart = new DateOnly(DateTime.UtcNow.AddHours(8).Year, DateTime.UtcNow.AddHours(8).Month, 1);
        await manager.PutAsync("/api/expenses", new() { DataObject = new
        {
            periodStart, items = new[] { new { category = "Salaries", amount = 180m }, new { category = "Rent", amount = 60m }, new { category = "Utilities", amount = 20m } },
        } });

        // dark = true：以系統深色模式開啟（前端跟隨 prefers-color-scheme 切換深色主題）
        async Task Shot(string username, string hash, string file, int width = 1440, int height = 900, bool dark = false)
        {
            var context = await browser.NewContextAsync(new()
            {
                ViewportSize = new() { Width = width, Height = height }, DeviceScaleFactor = 1,
                ColorScheme = dark ? ColorScheme.Dark : ColorScheme.Light,
            });
            var page = await context.NewPageAsync();
            await page.GotoAsync(server.BaseUrl + "/");
            await page.FillAsync("#login-username", username);
            await page.FillAsync("#login-password", ApiServerFixture.DemoPassword);
            await page.ClickAsync("#login-submit");
            await Expect(page.Locator("#who")).ToHaveTextAsync(username);
            if (hash != "") await page.GotoAsync(server.BaseUrl + "/#/" + hash);
            await Expect(page.Locator("body[data-loading]")).ToHaveCountAsync(0);
            await page.WaitForTimeoutAsync(700);   // 等長條圖的動畫
            await page.ScreenshotAsync(new() { Path = Path.Combine(output, file), FullPage = false, Animations = ScreenshotAnimations.Disabled });
            await context.CloseAsync();
        }

        try
        {
            var login = await browser.NewPageAsync(new() { ViewportSize = new() { Width = 1440, Height = 900 } });
            await login.GotoAsync(server.BaseUrl + "/");
            await login.ScreenshotAsync(new() { Path = Path.Combine(output, "00-登入.png"), Animations = ScreenshotAnimations.Disabled });

            await Shot("boss", "", "01-老闆-總部儀表板.png");
            await Shot("boss", "", "15-老闆-總部儀表板-深色.png", dark: true);
            await Shot("manager1", "reports", "16-店長-營運報表.png");
            await Shot("boss", "pnl", "02-老闆-損益表.png");
            await Shot("boss", "settings", "03-老闆-餐廳設定.png");
            await Shot("boss", "policies", "13-老闆-核准規則.png");
            await Shot("manager1", "campaigns", "14-店長-庫存活動.png");
            await Shot("manager1", "", "04-店長-首頁待辦.png");
            await Shot("manager1", "variance", "05-店長-食材差異.png");
            await Shot("staff1", "", "06-店員-現場作業.png");
            await Shot("staff1", "serve", "07-正餐-出餐.png");

            foreach (var (type, file) in new[] { ("QuickService", "08-速食-快速出餐.png"), ("Beverage", "09-飲料-出杯盤.png"), ("Buffet", "10-吃到飽-備餐補台.png") })
            {
                await boss.PostAsync("/api/settings/preset", new() { DataObject = new { scale = "SingleStore", businessType = type } });
                await Shot("staff1", "serve", file);
            }
            await boss.PostAsync("/api/settings/preset", new() { DataObject = new { scale = "Chain", businessType = "QuickService" } });
            await Shot("boss", "", "11-大型連鎖-老闆儀表板.png");
            await Shot("staff1", "", "12-手機-店員首頁.png", 390, 844);
        }
        finally
        {
            await boss.PostAsync("/api/settings/preset", new() { DataObject = new { scale = "SingleStore", businessType = "FullService" } });
        }
    }
}
