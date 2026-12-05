using Microsoft.Playwright;
using Xunit.Abstractions;
using static Microsoft.Playwright.Assertions;

namespace InventoryApi.E2E;

/// <summary>
/// 只在設定環境變數 E2E_DEMO=1 時執行的測試（平常執行 dotnet test 會略過，不會跳出瀏覽器）
/// </summary>
public sealed class DemoFactAttribute : FactAttribute
{
    public DemoFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("E2E_DEMO") != "1")
            Skip = "畫面示範：設定環境變數 E2E_DEMO=1 才會執行（見 docs/local-testing.md）";
    }
}

/// <summary>
/// 畫面示範：開啟看得見的瀏覽器，用滑鼠游標一步步操作，把完整的業務流程走一遍。
/// </summary>
/// <remarks>
/// 與 <see cref="BusinessFlowTests"/> 的差別：那裡直接呼叫 API、幾秒內跑完，用來自動驗證；
/// 這裡放慢速度、操作畫面上的按鈕，讓人看得到每一步發生什麼事（給技術主管或面試時展示用）。
/// 每一步之後仍然有斷言，所以它同時也是一個真正的測試：結果不對就會失敗。
///
/// 畫面是 Demo/console.html（只呼叫 API、不含業務規則）。頁面載入在 http://demo.local/，
/// 頁面送出的 /api/* 請求由 Playwright 轉送到 ApiServerFixture 啟動的 API（E2E 專用資料庫，不影響開發資料）。
///
/// 執行方式（PowerShell）：$env:E2E_DEMO="1"; dotnet test tests/InventoryApi.E2E --filter DemoWalkthroughTests
/// 可用 E2E_DEMO_SPEED 調整速度（預設 1，2＝兩倍慢）；錄影存在 E2E_DEMO_VIDEO_DIR（預設系統暫存資料夾）
/// </remarks>
[Collection(E2ECollection.Name)]
public class DemoWalkthroughTests(ApiServerFixture server, ITestOutputHelper output)
{
    private const string DemoOrigin = "http://demo.local";
    private const string Password = ApiServerFixture.DemoPassword;

    private static readonly double Speed =
        double.TryParse(Environment.GetEnvironmentVariable("E2E_DEMO_SPEED"), out var s) && s > 0 ? s : 1;

    private IPage _page = null!;
    private float _mouseX = 700, _mouseY = 400;   // 游標目前的位置：下一次移動從這裡開始，畫面上才看得到移動的軌跡

    [DemoFact]
    public async Task 畫面示範_出餐_叫貨_核准_收貨_結案_報表()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new()
        {
            Headless = false,                          // 看得見的瀏覽器視窗
            Args = ["--window-size=1540,1020"],
        });
        var videoDir = Environment.GetEnvironmentVariable("E2E_DEMO_VIDEO_DIR")
                       ?? Path.Combine(Path.GetTempPath(), "inventory-demo-video");
        await using var context = await browser.NewContextAsync(new()
        {
            ViewportSize = new() { Width = 1500, Height = 900 },
            RecordVideoDir = videoDir,
            RecordVideoSize = new() { Width = 1500, Height = 900 },
        });
        await context.AddInitScriptAsync(CursorScript);
        await RouteToApiAsync(context);

        _page = await context.NewPageAsync();
        await _page.GotoAsync(DemoOrigin + "/");
        await _page.Mouse.MoveAsync(_mouseX, _mouseY);

        await StepAsync("這是 API 示範：每個按鈕都會呼叫真正啟動的 ASP.NET Core API，下方會列出每一次呼叫與狀態碼", 3500);

        // ---------- 1. 店長登入，看到總店的庫存 ----------
        await StepAsync("步驟 1：總店店長登入，看得到食材庫存與單價");
        await LoginAsync("manager1");
        await Expect(Stock("高麗菜")).ToContainTextAsync("5000");
        await Expect(_page.Locator("#stock")).ToContainTextAsync("0.05");

        // ---------- 2. 員工登入、出餐 ----------
        await StepAsync("步驟 2：員工登入。員工看得到庫存，但看不到任何金額");
        await LoginAsync("staff1");
        await Expect(_page.Locator("#stock")).ToContainTextAsync("（看不到）");

        await StepAsync("步驟 3：員工出餐 2 份高麗菜炒肉飯，依配方扣掉每一種食材（高麗菜每份 150g）");
        await TypeAsync("#serveQty", "2");
        await ClickAsync("#serve");
        await Expect(Stock("高麗菜")).ToContainTextAsync("4700");
        await StepAsync("高麗菜 5000 − 300 = 4700，豬肉片、白飯也一起扣了（同一個交易）", 2500);

        await StepAsync("步驟 4：出餐 100 份，庫存不夠 → 回 422，列出所有不足的食材，而且整筆都不扣");
        await TypeAsync("#serveQty", "100");
        await ClickAsync("#serve");
        await Expect(_page.Locator("#message")).ToContainTextAsync("庫存不足");
        await Expect(Stock("高麗菜")).ToContainTextAsync("4700");
        await StepAsync("高麗菜仍然是 4700：只要有一項不夠，就一項都不扣", 3000);

        // ---------- 3. 叫貨與核准 ----------
        await StepAsync("步驟 5：店長叫 3000g 高麗菜。總店沒有設定核准規則，所以要老闆核准");
        await LoginAsync("manager1");
        await SelectAsync("#poIngredient", "高麗菜");
        await TypeAsync("#poQty", "3000");
        await ClickAsync("#createPo");
        await Expect(_page.Locator("#order")).ToContainTextAsync("待核准");
        await Expect(_page.Locator("#order")).ToContainTextAsync("需要老闆核准");

        await StepAsync("步驟 6：店長試著自己核准 → 403，超出權限的單只有老闆能核准");
        await ClickAsync("#approvePo");
        await Expect(_page.Locator("#message")).ToContainTextAsync("403");
        await PauseAsync(2000);

        await StepAsync("步驟 7：老闆登入並核准（核准時會帶上看到的版本號，避免核准到被改過的內容）");
        await LoginAsync("boss");
        await ClickAsync("#approvePo");
        await Expect(_page.Locator("#order")).ToContainTextAsync("已核准");

        // ---------- 4. 收貨 ----------
        await StepAsync("步驟 8：貨到了。員工收貨：實收 1800g，200g 菜葉爛掉拒收（拒收不入庫）");
        await LoginAsync("staff1");
        await TypeAsync("#accepted", "1800");
        await TypeAsync("#rejected", "200");
        await TypeAsync("#rejectReason", "外層菜葉爛掉");
        await ClickAsync("#receive");
        await Expect(_page.Locator("#order")).ToContainTextAsync("部分到貨");
        await Expect(Stock("高麗菜")).ToContainTextAsync("6500");
        await StepAsync("高麗菜 4700 + 1800 = 6500；叫貨單變成「部分到貨」", 2500);

        await StepAsync("步驟 9：模擬網路慢、連按兩次收貨：用剛才的版本號再送一次 → 409，庫存不會再加");
        await ClickAsync("#replay");
        await Expect(_page.Locator("#message")).ToContainTextAsync("409");
        await Expect(Stock("高麗菜")).ToContainTextAsync("6500");
        await PauseAsync(2500);

        await StepAsync("步驟 10：供應商說剩下的 1200g 不補了，店長短收結案（之後不能再收貨）");
        await LoginAsync("manager1");
        await TypeAsync("#closeReason", "供應商缺貨，剩下的不補");
        await ClickAsync("#closePo");
        await Expect(_page.Locator("#order")).ToContainTextAsync("短收結案");

        // ---------- 5. 報表與權限 ----------
        await StepAsync("步驟 11：店長看今天的營運快報：2 份、營業額 240 元、進貨 1800g × 0.05 = 90 元（拒收的不算）");
        await ClickAsync("#report");
        await Expect(_page.Locator("#reportTable")).ToContainTextAsync("240");
        await Expect(_page.Locator("#reportTable")).ToContainTextAsync("90");
        await PauseAsync(3000);

        await StepAsync("步驟 12：員工查營運快報 → 403。員工只能看營運資訊，看不到營業額與成本");
        await LoginAsync("staff1");
        await ClickAsync("#report");
        await Expect(_page.Locator("#reportTable")).ToContainTextAsync("403");

        await StepAsync("示範結束：以上每一步都有斷言，結果不對這個測試就會失敗", 4000);

        var videoPath = await _page.Video!.PathAsync();
        await context.CloseAsync();   // 關閉後錄影檔才會寫完
        output.WriteLine($"錄影檔：{videoPath}");
    }

    // ==================== 操作畫面的小工具：全部放慢、游標移動看得到 ====================

    private ILocator Stock(string ingredient) =>
        _page.Locator("#stock tr", new() { HasText = ingredient }).Locator(".stock");

    private async Task StepAsync(string caption, int pauseMs = 1600)
    {
        await _page.EvaluateAsync("text => window.demoCaption(text)", caption);
        await PauseAsync(pauseMs);
    }

    private Task PauseAsync(int ms) => Task.Delay((int)(ms * Speed));

    private async Task LoginAsync(string username)
    {
        await TypeAsync("#username", username);
        await TypeAsync("#password", Password);
        await ClickAsync("#login");
        await Expect(_page.Locator("#who")).ToContainTextAsync(username);
        await PauseAsync(1200);
    }

    /// <summary>把游標從目前位置一小步一小步移到元素中央（約 0.6 秒），畫面上看得到移動的軌跡</summary>
    private async Task MoveToAsync(string selector)
    {
        var target = _page.Locator(selector);
        await target.ScrollIntoViewIfNeededAsync();
        var box = await target.BoundingBoxAsync() ?? throw new InvalidOperationException($"找不到 {selector}");
        float toX = box.X + box.Width / 2, toY = box.Y + box.Height / 2;
        const int steps = 40;
        for (var i = 1; i <= steps; i++)
        {
            var t = (float)i / steps;
            var ease = t < 0.5 ? 2 * t * t : 1 - MathF.Pow(-2 * t + 2, 2) / 2;   // 先加速再減速，比等速自然
            await _page.Mouse.MoveAsync(_mouseX + (toX - _mouseX) * ease, _mouseY + (toY - _mouseY) * ease);
            await Task.Delay((int)(15 * Speed));
        }
        (_mouseX, _mouseY) = (toX, toY);
        await PauseAsync(250);
    }

    private async Task ClickAsync(string selector)
    {
        await MoveToAsync(selector);
        await _page.Mouse.DownAsync();
        await Task.Delay((int)(120 * Speed));
        await _page.Mouse.UpAsync();
        await PauseAsync(900);
    }

    /// <summary>點進輸入框、清空，再一個字一個字打進去</summary>
    private async Task TypeAsync(string selector, string text)
    {
        await ClickAsync(selector);
        await _page.Keyboard.PressAsync("Control+A");
        await _page.Keyboard.PressAsync("Backspace");
        await _page.Keyboard.TypeAsync(text, new() { Delay = (float)(110 * Speed) });
        await PauseAsync(400);
    }

    /// <summary>移到下拉選單上，再選擇選項（不展開原生選單，避免選單蓋住畫面）</summary>
    private async Task SelectAsync(string selector, string label)
    {
        await MoveToAsync(selector);
        await _page.Locator(selector).SelectOptionAsync(new SelectOptionValue { Label = label });
        await PauseAsync(700);
    }

    /// <summary>頁面從假的網域 demo.local 載入；/api/* 轉送到真正的 API（同一個網域，不需要開 CORS）</summary>
    private async Task RouteToApiAsync(IBrowserContext context)
    {
        var html = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Demo", "console.html"));
        await context.RouteAsync(DemoOrigin + "/**", async route =>
        {
            var url = new Uri(route.Request.Url);
            if (url.AbsolutePath.StartsWith("/api/", StringComparison.Ordinal))
            {
                var response = await route.FetchAsync(new() { Url = server.BaseUrl + url.PathAndQuery });
                await route.FulfillAsync(new() { Response = response });
            }
            else
            {
                await route.FulfillAsync(new() { ContentType = "text/html; charset=utf-8", Body = html });
            }
        });
    }

    /// <summary>
    /// 畫面上的滑鼠游標：Playwright 移動的是「虛擬」滑鼠，瀏覽器不會畫出游標，
    /// 所以在頁面上放一個跟著 mousemove 移動的箭頭，按下時出現紅色圓圈
    /// </summary>
    private const string CursorScript = """
        window.addEventListener('DOMContentLoaded', () => {
          const cursor = document.createElement('div');
          cursor.innerHTML = '<svg width="28" height="28" viewBox="0 0 24 24"><path d="M3 2l7 19 2.6-7.6L20 11z" fill="#111" stroke="#fff" stroke-width="1.6" stroke-linejoin="round"/></svg>';
          Object.assign(cursor.style, { position: 'fixed', left: '-40px', top: '-40px', zIndex: 2147483647,
            pointerEvents: 'none', transform: 'translate(-3px,-2px)', filter: 'drop-shadow(1px 2px 2px rgba(0,0,0,.35))' });
          const ring = document.createElement('div');
          Object.assign(ring.style, { position: 'fixed', width: '34px', height: '34px', marginLeft: '-17px', marginTop: '-17px',
            borderRadius: '50%', border: '3px solid #e0352b', opacity: 0, zIndex: 2147483646, pointerEvents: 'none',
            transition: 'opacity .25s, transform .25s', transform: 'scale(.4)' });
          document.body.append(ring, cursor);
          document.addEventListener('mousemove', e => {
            cursor.style.left = e.clientX + 'px'; cursor.style.top = e.clientY + 'px';
            ring.style.left = e.clientX + 'px'; ring.style.top = e.clientY + 'px';
          }, true);
          document.addEventListener('mousedown', () => { ring.style.opacity = 1; ring.style.transform = 'scale(1)'; }, true);
          document.addEventListener('mouseup', () => setTimeout(() => { ring.style.opacity = 0; ring.style.transform = 'scale(.4)'; }, 250), true);
        });
        """;
}
