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
            Skip = "畫面示範：設定環境變數 E2E_DEMO=1 才會執行（見 docs/本地測試流程.md）";
    }
}

/// <summary>
/// 畫面示範：開啟看得見的瀏覽器，用滑鼠游標一步步操作，把完整的業務流程走一遍；
/// 老闆、店長、店員登入後的畫面（配色、區塊、按鈕、資料）依權限清單而不同（PR 2-8）。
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
    public async Task 畫面示範_老闆店長店員的畫面不同_出餐_叫貨_核准_收貨_結案_報表()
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
        var failed = false;
        try
        {
        await _page.GotoAsync(DemoOrigin + "/");
        await _page.Mouse.MoveAsync(_mouseX, _mouseY);

        await StepAsync("這是 API 示範：老闆、店長、店員登入後看到的畫面都不同。畫面依登入時後端回傳的「權限清單」決定，下方列出每一次 API 呼叫", 4000);

        // ---------- 1. 店員：現場作業畫面 ----------
        await StepAsync("步驟 1：店員登入 → 橘色的「現場作業」畫面：大大的出餐按鈕、收貨、該補貨的食材。權限只有 8 項，看不到任何金額");
        await LoginAsync("staff1");
        await Expect(_page.Locator("body")).ToHaveClassAsync("role-staff");
        await Expect(_page.Locator("#perms")).ToContainTextAsync("權限 8 項");
        await Expect(_page.Locator("#sec-serve")).ToBeVisibleAsync();
        await Expect(_page.Locator("#sec-report")).ToBeHiddenAsync();
        await Expect(_page.Locator("#sec-overview")).ToBeHiddenAsync();
        await Expect(_page.Locator("#stockHead")).Not.ToContainTextAsync("單價");
        await PauseAsync(2500);

        await StepAsync("步驟 2：店員出餐 2 份高麗菜炒肉飯，依配方扣掉每一種食材（高麗菜每份 150g）");
        await TypeAsync("#serveQty", "2");
        await ClickAsync("#serve");
        await Expect(Stock("高麗菜")).ToContainTextAsync("4700");
        await StepAsync("高麗菜 5000 − 300 = 4700，豬肉片、白飯也在同一個交易裡一起扣掉", 2200);

        await StepAsync("步驟 3：出餐 100 份，庫存不夠 → 422，列出所有不足的食材，而且整筆都不扣");
        await TypeAsync("#serveQty", "100");
        await ClickAsync("#serve");
        await Expect(_page.Locator("#message")).ToContainTextAsync("庫存不足");
        await Expect(Stock("高麗菜")).ToContainTextAsync("4700");
        await PauseAsync(2500);

        await StepAsync("步驟 4：店員發現 200g 高麗菜放太久爛掉了，登記損耗（原因只能從固定清單選，沒有「其他」），庫存跟著扣掉");
        await SelectAsync("#wasteIngredient", "高麗菜");
        await TypeAsync("#wasteQty", "200");
        await SelectAsync("#wasteReason", "過期腐壞");
        await TypeAsync("#wasteNote", "冷藏太久");
        await ClickAsync("#logWaste");
        await Expect(_page.Locator("#wasteList")).ToContainTextAsync("過期腐壞（冷藏太久）");
        await Expect(Stock("高麗菜")).ToContainTextAsync("4500");
        await StepAsync("高麗菜 4700 − 200 = 4500。月底差異報表會把「已登記的損耗」和「無法解釋的差異」分開", 2500);

        // ---------- 2. 店長：門市管理畫面 ----------
        await StepAsync("步驟 5：店長登入 → 綠色的「門市管理」畫面：看得到單價與建議叫貨量，可以叫貨、收貨、看報表。權限 21 項：不能定單價、改總部商品、核准超出規則的單、改核准規則與系統設定");
        await LoginAsync("manager1");
        await Expect(_page.Locator("body")).ToHaveClassAsync("role-manager");
        await Expect(_page.Locator("#perms")).ToContainTextAsync("權限 21 項");
        await Expect(_page.Locator("#sec-po-create")).ToBeVisibleAsync();
        await Expect(_page.Locator("#stockHead")).ToContainTextAsync("單價");
        await Expect(_page.Locator("#sec-overview")).ToBeHiddenAsync();
        await PauseAsync(2500);

        await StepAsync("步驟 6：店長叫 3000g 高麗菜。總店沒有設定核准規則，所以要老闆核准：店長的核准按鈕是停用的");
        await SelectAsync("#poIngredient", "高麗菜");
        await TypeAsync("#poQty", "3000");
        await ClickAsync("#createPo");
        await Expect(_page.Locator("#order")).ToContainTextAsync("待核准");
        await Expect(_page.Locator("#order")).ToContainTextAsync("需要老闆核准");
        await Expect(_page.Locator("#approvePo")).ToBeDisabledAsync();
        await MoveToAsync("#approvePo");
        var orderId = await _page.EvaluateAsync<int>("() => order.id");
        await PauseAsync(2500);

        // ---------- 3. 老闆：總部視角 ----------
        await StepAsync("步驟 7：老闆登入 → 深藍色的「總部視角」：重點數字、各門市營業額長條圖、近 7 天趨勢，待核准的單用黃色標出來。權限 26 項");
        await LoginAsync("boss");
        await Expect(_page.Locator("body")).ToHaveClassAsync("role-owner");
        await Expect(_page.Locator("#perms")).ToContainTextAsync("權限 26 項");
        await Expect(_page.Locator("#sec-overview")).ToBeVisibleAsync();
        await Expect(_page.Locator("#kpiSales")).ToHaveTextAsync("240");          // 數字從 0 跑到 240
        await Expect(_page.Locator("#kpiPending")).ToHaveTextAsync("1");
        await Expect(_page.Locator("#kpiPendingCard")).ToHaveClassAsync("kpi attention");
        await Expect(_page.Locator("#storeBars")).ToContainTextAsync("高雄總店");
        await Expect(_page.Locator("#kpiCostSub")).ToContainTextAsync("目標 30%");             // 正餐的建議值
        await Expect(_page.Locator("#kpiCostCard")).ToHaveClassAsync("kpi attention");      // 36.9% 超過目標
        await Expect(_page.Locator("#overview")).ToContainTextAsync("240");      // 表格檢視（圖表的文字版）
        await Expect(_page.Locator("#kpiWaste")).ToHaveTextAsync("10");          // 200g × 0.05
        await Expect(_page.Locator("#kpiWasteSub")).ToContainTextAsync("占營業額 4.2%");
        await Expect(_page.Locator("#sec-serve")).ToBeHiddenAsync();   // 總部的首頁不放出餐
        await PauseAsync(2500);

        await StepAsync("滑鼠移到長條或折線上的點，會顯示那一家門市、那一天的數字");
        await MoveToAsync("#storeBars .bar-row:first-child .bar-track");
        await Expect(_page.Locator("#tooltip")).ToContainTextAsync("高雄總店：營業額 240 元");
        await PauseAsync(1800);
        await MoveToAsync("#trend .hit:last-of-type");
        await Expect(_page.Locator("#tooltip")).ToContainTextAsync("營業額 240 元");
        await PauseAsync(1800);

        await StepAsync($"步驟 8：老闆在待核准清單核准叫貨單 #{orderId}");
        await ClickAsync($"#pending tr[data-id=\"{orderId}\"] button.approve");
        await Expect(_page.Locator("#order")).ToContainTextAsync("已核准");
        await Expect(_page.Locator("#kpiPending")).ToHaveTextAsync("0");          // 處理完，黃色標示消失
        await Expect(_page.Locator("#kpiPendingCard")).ToHaveClassAsync("kpi");
        await PauseAsync(2000);

        // ---------- 4. 店員收貨 ----------
        await StepAsync("步驟 9：貨到了。店員在「收貨入庫」選擇這張單：實收 1800g，200g 菜葉爛掉拒收（拒收不入庫）");
        await LoginAsync("staff1");
        await ClickAsync($"#receivable button.pick[data-id=\"{orderId}\"]");
        await TypeAsync("#accepted", "1800");
        await TypeAsync("#rejected", "200");
        await TypeAsync("#rejectReason", "外層菜葉爛掉");
        await ClickAsync("#receive");
        await Expect(_page.Locator("#receiveOrder")).ToBeVisibleAsync();         // 店員畫面上看得到的狀態（目前的叫貨單區塊不在店員的首頁）
        await Expect(_page.Locator("#receiveOrder")).ToContainTextAsync("部分到貨");
        await Expect(Stock("高麗菜")).ToContainTextAsync("6300");
        await StepAsync("高麗菜 4500 + 1800 = 6300；叫貨單變成「部分到貨」", 2200);

        await StepAsync("步驟 10：模擬網路慢、連按兩次收貨：用剛才的版本號再送一次 → 409，庫存不會再加");
        await ClickAsync("#replay");
        await Expect(_page.Locator("#message")).ToContainTextAsync("409");
        await Expect(Stock("高麗菜")).ToContainTextAsync("6300");
        await PauseAsync(2500);

        // ---------- 5. 店長結案、看報表 ----------
        await StepAsync("步驟 11：供應商說剩下的 1200g 不補了，店長短收結案");
        await LoginAsync("manager1");
        await TypeAsync("#closeReason", "供應商缺貨，剩下的不補");
        await ClickAsync("#closePo");
        await Expect(_page.Locator("#order")).ToContainTextAsync("短收結案");

        await StepAsync("步驟 12：店長看今天的營運快報（營業額 240 元、進貨 1800g × 0.05 = 90 元，拒收的不算），再看損耗報表：過期腐壞 10 元，占營業額 4.2%");
        await ClickAsync("#report");
        await Expect(_page.Locator("#reportTable")).ToContainTextAsync("240");
        await Expect(_page.Locator("#reportTable")).ToContainTextAsync("90");
        await PauseAsync(2000);
        await ClickAsync("#wasteReport");
        await Expect(_page.Locator("#wasteSummary")).ToContainTextAsync("損耗合計 10");
        await Expect(_page.Locator("#wasteReportTable")).ToContainTextAsync("過期腐壞");
        await PauseAsync(3000);

        // ---------- 6. 隱藏按鈕不等於權限檢查 ----------
        await StepAsync("步驟 13：店員的畫面沒有報表。但隱藏按鈕只是讓畫面好用，真正的權限檢查在後端：店員直接呼叫報表 API 一樣是 403");
        await LoginAsync("staff1");
        await Expect(_page.Locator("#sec-report")).ToBeHiddenAsync();
        await PauseAsync(1500);
        var direct = await _page.EvaluateAsync<int>(
            "async () => (await window.demoApi('GET', '/api/reports/daily-summary?from=2026-01-01&to=2026-01-01')).status");
        Assert.Equal(403, direct);
        await Expect(_page.Locator("#sec-log")).ToContainTextAsync("daily-summary?from=2026-01-01&to=2026-01-01 → 403");
        await PauseAsync(3000);

        // ---------- 7. 盤點（PR 2-11） ----------
        await StepAsync("步驟 14：店長開始盤點。每週只盤高價、易壞的食材（部分盤點），這次只盤高麗菜");
        await LoginAsync("manager1");
        await SelectAsync("#countScope", "只盤 高麗菜");
        await ClickAsync("#startCount");
        await Expect(_page.Locator("#countInfo")).ToContainTextAsync("盤點中");
        await Expect(_page.Locator("#countInfo")).ToContainTextAsync("部分盤點");
        await PauseAsync(1800);

        await StepAsync("步驟 15：店員盲盤：盤點單上只有食材名稱，看不到系統數量（看得到就會照抄），連庫存表上的高麗菜也暫時隱藏。實際數到 6250g，送出");
        await LoginAsync("staff1");
        await Expect(_page.Locator("#countHead")).Not.ToContainTextAsync("系統數量");
        await Expect(Stock("高麗菜")).ToContainTextAsync("盤點中");
        await MoveToAsync("#stock tr:has-text('高麗菜') .stock");
        await PauseAsync(1200);
        await TypeAsync("#countLines input[data-ingredient]", "6250");
        await ClickAsync("#saveCount");
        await Expect(_page.Locator("#countInfo")).ToContainTextAsync("已盤 1／1 項");
        await ClickAsync("#submitCount");
        await Expect(_page.Locator("#countInfo")).ToContainTextAsync("待確認");
        await Expect(_page.Locator("#countHead")).Not.ToContainTextAsync("系統數量");   // 送出之後，店員一樣看不到
        await PauseAsync(1800);

        await StepAsync("步驟 16：店長檢視：系統 6300g、實盤 6250g，短少 50g（差異金額 −2.5 元，占 0.8%）。確認後庫存＝庫存＋差異");
        await LoginAsync("manager1");
        await Expect(_page.Locator("#countHead")).ToContainTextAsync("系統數量");
        await Expect(_page.Locator("#countLines")).ToContainTextAsync("6300");
        await Expect(_page.Locator("#countLines")).ToContainTextAsync("-50");
        await Expect(_page.Locator("#countSummary")).ToContainTextAsync("差異金額 -2.5");
        await Expect(_page.Locator("#countSummary")).ToContainTextAsync("0.8%");
        await PauseAsync(2500);
        await ClickAsync("#confirmCount");
        await Expect(_page.Locator("#message")).ToContainTextAsync("已確認");
        await Expect(_page.Locator("#countInfo")).ToContainTextAsync("目前沒有進行中的盤點");
        await Expect(Stock("高麗菜")).ToContainTextAsync("6250");
        await StepAsync("高麗菜 6300 − 50 = 6250。差異記在庫存異動（類型：盤點差異），月底差異報表會用到", 2500);

        // ---------- 8. 餐廳規模與業態（PR 2-9） ----------
        await StepAsync("步驟 17：老闆把餐廳設定改成「大型連鎖・速食」：總部不再自己叫貨、收貨、登記損耗與盤點（權限 26 → 21 項；確認盤點仍可以），食材成本率目標變成速食的 29%");
        await LoginAsync("boss");
        await Expect(_page.Locator("#settingsNow")).ToContainTextAsync("單店・正餐");
        await SelectAsync("#presetScale", "大型連鎖");
        await SelectAsync("#presetType", "速食");
        await ClickAsync("#applyPreset");
        await Expect(_page.Locator("#settingsNow")).ToContainTextAsync("大型連鎖・速食");
        await Expect(_page.Locator("#perms")).ToContainTextAsync("權限 21 項");
        await Expect(_page.Locator("#kpiCostSub")).ToContainTextAsync("目標 29%");
        await PauseAsync(3500);

        await StepAsync("示範結束：三種身分的畫面由後端的權限清單決定；每一步都有斷言，結果不對這個測試就會失敗", 4000);

        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            // 先還原系統設定（最重要：不還原會影響之後的 E2E 測試），再收尾錄影；
            // 收尾放在巢狀的 finally：還原丟出例外時，錄影一樣會關閉、寫完
            try
            {
                await RestoreSettingsAsync(failed);
            }
            finally
            {
                try
                {
                    // 關閉頁面後錄影檔才會寫完，失敗時也能看錄影找原因
                    var videoPath = await _page.Video!.PathAsync();
                    await context.CloseAsync();
                    output.WriteLine($"錄影檔：{videoPath}");
                }
                catch (Exception ex) when (failed)
                {
                    output.WriteLine($"（示範已失敗）收尾錄影時也發生錯誤：{ex.Message}");
                }
            }
        }
    }

    /// <summary>
    /// 示範改過系統設定：改回預設（單店・正餐），和其他 E2E 測試一起執行時才不會影響它們。
    /// 示範本身已經失敗時，還原失敗只記錄下來，不蓋掉原本的失敗原因
    /// </summary>
    private async Task RestoreSettingsAsync(bool demoFailed)
    {
        try
        {
            await using var boss = await server.LoginAsAsync("boss");
            var restore = await boss.PostAsync("/api/settings/preset",
                new() { DataObject = new { scale = "SingleStore", businessType = "FullService" } });
            var period = await boss.PutAsync("/api/settings", new() { DataObject = new { reportingPeriod = "CalendarMonth" } });
            if (!restore.Ok || !period.Ok)
                throw new InvalidOperationException($"還原系統設定失敗：{restore.Status}／{period.Status}");
        }
        catch (Exception ex) when (demoFailed)
        {
            output.WriteLine($"（示範已失敗）還原系統設定時也發生錯誤：{ex.Message}");
        }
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
        await Expect(_page.Locator("body[data-loading]")).ToHaveCountAsync(0);   // 等各區塊載入完、版面不再移動，才開始點擊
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
