using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Tests;

/// <summary>
/// 盤點（PR 2-11，設計文件 3.9 節）：全盤與部分盤點、盲盤、輸入時的快照、送出、確認與依差異調整庫存。
/// </summary>
/// <remarks>
/// 每個測試建立自己的門市（店長、員工、兩項食材、一項商品），不受其他測試的資料影響。
/// 高麗菜 5000g、單價 0.05；豬肉 2000g、單價 0.3（庫存價值 250 ＋ 600 ＝ 850）。商品配方：高麗菜 300g、豬肉 100g。
/// 會修改系統設定的測試都在 finally 套用回預設，並確認還原成功。
/// </remarks>
[Collection(DatabaseCollection.Name)]
public class InventoryCountTests(DatabaseFixture db, ApiFactory api)
{
    [Fact]
    public async Task 全盤_員工盲盤_送出後店長看得到差異_確認後依差異調整庫存()
    {
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);

        // 盲盤：盤點中的盤點表看不到系統數量
        var sheet = await GetAsync(s.Staff, count);
        Assert.Equal(2, sheet.GetProperty("lines").GetArrayLength());
        Assert.All(sheet.GetProperty("lines").EnumerateArray(), l => Assert.Equal(JsonValueKind.Null, l.GetProperty("systemQty").ValueKind));

        await CountAsync(s.Staff, count, (s.Cabbage, 4900m), (s.Pork, 2000m));
        await SubmitAsync(s.Staff, count);

        // 送出後，確認的人（店長）看得到系統數量、差異與差異金額；員工仍然看不到
        var review = await GetAsync(s.Manager, count);
        var cabbage = Line(review, s.Cabbage);
        Assert.Equal((5000m, -100m, -5m), (cabbage.GetProperty("systemQty").GetDecimal(),
            cabbage.GetProperty("varianceQty").GetDecimal(), cabbage.GetProperty("varianceValue").GetDecimal()));
        Assert.Equal(JsonValueKind.Null, Line(await GetAsync(s.Staff, count), s.Cabbage).GetProperty("systemQty").ValueKind);

        var confirmed = await ConfirmAsync(s.Manager, count, review);
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        var done = await confirmed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Completed", done.GetProperty("status").GetString());
        Assert.False(done.GetProperty("confirmedByCounter").GetBoolean());

        Assert.Equal(4900m, await StockAsync(s.Manager, s.Cabbage));
        Assert.Equal(2000m, await StockAsync(s.Manager, s.Pork));
        // 盤點差異寫成「盤點」類型的異動紀錄，連到盤點單；沒有差異的品項不寫
        await using var ctx = db.CreateContext();
        var logs = await ctx.StockLogs.Where(l => l.InventoryCountId == count).ToListAsync();
        Assert.Equal((Models.StockLogType.Count, -100m, s.Cabbage), (logs.Single().Type, logs.Single().Change, logs.Single().IngredientId));
        // 差異記在實際盤點的時間（月底盤點、隔天確認，差異仍屬於盤點的那個月）
        var countedAt = (await ctx.InventoryCountLines.SingleAsync(l => l.InventoryCountId == count && l.IngredientId == s.Cabbage)).CountedAt;
        Assert.Equal(countedAt, logs.Single().CreatedAt);
    }

    [Fact]
    public async Task 盤點中照常出餐_確認時保留輸入數量之後的異動()
    {
        // 高麗菜在 5000 時盤到 4000（差異 −1000），之後出餐又用掉 300：確認後應該是 3700，而不是把庫存直接設成 4000
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 4000m), (s.Pork, 2000m));
        await ServeAsync(s);   // 盤點輸入之後才出餐
        await SubmitAsync(s.Staff, count);

        var confirmed = await ConfirmAsync(s.Manager, count, await GetAsync(s.Manager, count));

        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        Assert.Equal(3700m, await StockAsync(s.Manager, s.Cabbage));
        Assert.Equal(1900m, await StockAsync(s.Manager, s.Pork));
    }

    [Fact]
    public async Task 重新輸入同一項食材_快照改成重新輸入當時的系統數量()
    {
        // 第一次輸入時系統 5000；出餐後系統 4700，重新輸入 4600：差異以 4700 為準（−100），不是 5000
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 4000m), (s.Pork, 2000m));
        await ServeAsync(s);
        await CountAsync(s.Staff, count, (s.Cabbage, 4600m));
        await SubmitAsync(s.Staff, count);

        var cabbage = Line(await GetAsync(s.Manager, count), s.Cabbage);
        Assert.Equal((4700m, -100m), (cabbage.GetProperty("systemQty").GetDecimal(), cabbage.GetProperty("varianceQty").GetDecimal()));
    }

    [Fact]
    public async Task 整張重送時數量沒變的項目不更新_不會換掉別人輸入的快照與輸入者()
    {
        // 員工在系統 5000 時盤到高麗菜 4000；出餐後系統 4700。店長按「儲存」把整張表重送（高麗菜一樣是 4000）：
        // 高麗菜的快照要維持 5000、輸入者維持員工，否則差異從 −1000 變成 −700，確認後庫存多算 300
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 4000m));
        await ServeAsync(s);
        await CountAsync(s.Manager, count, (s.Cabbage, 4000m), (s.Pork, 1900m));
        await SubmitAsync(s.Manager, count);

        var review = await GetAsync(s.Manager, count);
        var cabbage = Line(review, s.Cabbage);
        Assert.Equal((5000m, -1000m), (cabbage.GetProperty("systemQty").GetDecimal(), cabbage.GetProperty("varianceQty").GetDecimal()));
        Assert.NotEqual(s.ManagerName, cabbage.GetProperty("countedBy").GetString());
        Assert.Equal(1900m, Line(review, s.Pork).GetProperty("systemQty").GetDecimal());   // 豬肉是店長在出餐之後才盤的
    }

    [Fact]
    public async Task 先記在紙上之後才輸入_帶上實際盤點時間_系統數量回推到那個時間()
    {
        // 9:00 數到高麗菜 4900（系統 5000，短少 100），9:15 出餐用掉 300（系統 4700），9:30 才輸入：
        // 帶上實際盤點時間，快照回推成 5000，差異 −100；確認後 4700 − 100 ＝ 4600（不是把出餐算成短少，變成 4900 − 0）
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        var countedAt = DateTimeOffset.UtcNow;
        await Task.Delay(50);
        await ServeAsync(s);

        var response = await s.Staff.PutAsJsonAsync($"/api/inventory-counts/{count}/lines", new
        {
            lines = new object[] { new { ingredientId = s.Cabbage, countedQty = 4900m, countedAt }, new { ingredientId = s.Pork, countedQty = 1900m } },
        });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        await SubmitAsync(s.Staff, count);

        var review = await GetAsync(s.Manager, count);
        Assert.Equal((5000m, -100m), (Line(review, s.Cabbage).GetProperty("systemQty").GetDecimal(), Line(review, s.Cabbage).GetProperty("varianceQty").GetDecimal()));
        Assert.Equal(0m, Line(review, s.Pork).GetProperty("varianceQty").GetDecimal());   // 沒帶時間＝輸入當下（出餐之後）
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(s.Manager, count, review)).StatusCode);
        Assert.Equal(4600m, await StockAsync(s.Manager, s.Cabbage));

        // 實際盤點時間不能早於開始盤點、不能在未來（不容許誤差：未來的時間會把數完之後的出餐補進快照）
        var next = await StartAsync(s.Manager);
        foreach (var bad in new[] { countedAt.AddMinutes(-1), DateTimeOffset.UtcNow.AddSeconds(20), DateTimeOffset.UtcNow.AddHours(1) })
        {
            var rejected = await s.Staff.PutAsJsonAsync($"/api/inventory-counts/{next}/lines",
                new { lines = new[] { new { ingredientId = s.Cabbage, countedQty = 1m, countedAt = bad } } });
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }
    }

    [Fact]
    public async Task 還有沒盤的品項不能送出_回422列出品項()
    {
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 5000m));

        var submit = await s.Staff.PostAsJsonAsync($"/api/inventory-counts/{count}/submit", new { });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, submit.StatusCode);
        Assert.Contains("豬肉", (await submit.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
    }

    [Fact]
    public async Task 部分盤點只盤指定的食材_同一家門市同時只能有一張進行中的盤點()
    {
        var s = await SetUpAsync();
        var partial = await StartAsync(s.Manager, ingredientIds: [s.Pork]);

        var sheet = await GetAsync(s.Staff, partial);
        Assert.Equal("Partial", sheet.GetProperty("scope").GetString());
        Assert.Equal([s.Pork], sheet.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("ingredientId").GetInt32()).ToArray());

        var second = await s.Manager.PostAsJsonAsync("/api/inventory-counts", new { });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);

        // 部分盤點只要盤完指定的食材就能送出、確認
        await CountAsync(s.Staff, partial, (s.Pork, 1990m));
        await SubmitAsync(s.Staff, partial);
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(s.Manager, partial, await GetAsync(s.Manager, partial))).StatusCode);
        Assert.Equal(1990m, await StockAsync(s.Manager, s.Pork));
        Assert.Equal(5000m, await StockAsync(s.Manager, s.Cabbage));
        // 完成後就可以開始下一張
        Assert.Equal(HttpStatusCode.Created, (await s.Manager.PostAsJsonAsync("/api/inventory-counts", new { })).StatusCode);
    }

    [Fact]
    public async Task 送出後不能再改數量_店長可以退回重盤_取消後不調整庫存()
    {
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 4000m), (s.Pork, 2000m));
        await SubmitAsync(s.Staff, count);

        var lateEdit = await s.Staff.PutAsJsonAsync($"/api/inventory-counts/{count}/lines",
            new { lines = new[] { new { ingredientId = s.Cabbage, countedQty = 4500 } } });
        Assert.Equal(HttpStatusCode.Conflict, lateEdit.StatusCode);

        // 店長覺得差太多，退回重盤：回到盤點中，員工可以修改
        var returned = await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/return", new { reason = "高麗菜差太多，請再數一次" });
        Assert.Equal(HttpStatusCode.OK, returned.StatusCode);
        Assert.Equal("InProgress", (await returned.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        await CountAsync(s.Staff, count, (s.Cabbage, 4950m));

        var cancelled = await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/cancel", new { reason = "改天再盤" });
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal(5000m, await StockAsync(s.Manager, s.Cabbage));   // 取消不調整庫存
        Assert.Equal(HttpStatusCode.Conflict, (await s.Staff.PostAsJsonAsync($"/api/inventory-counts/{count}/submit", new { })).StatusCode);
    }

    [Fact]
    public async Task 確認要帶最新的版本號_退回重盤又送出後用舊版本號回409()
    {
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 4000m), (s.Pork, 2000m));
        await SubmitAsync(s.Staff, count);
        var stale = await GetAsync(s.Manager, count);   // 店長看到的是「高麗菜 4000」

        await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/return", new { reason = "再數一次", recountIngredientIds = new[] { s.Cabbage } });
        await CountAsync(s.Staff, count, (s.Cabbage, 4800m));
        await SubmitAsync(s.Staff, count);

        // 用舊畫面確認：數字已經變了，不能確認到沒看過的內容（與核准叫貨單相同的原則）
        Assert.Equal(HttpStatusCode.Conflict, (await ConfirmAsync(s.Manager, count, stale)).StatusCode);
        Assert.Equal(5000m, await StockAsync(s.Manager, s.Cabbage));
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(s.Manager, count, await GetAsync(s.Manager, count))).StatusCode);
        Assert.Equal(4800m, await StockAsync(s.Manager, s.Cabbage));
    }

    [Fact]
    public async Task 同一人盤點又確認_沒有要求分開時允許但標記起來()
    {
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Manager, count, (s.Cabbage, 5000m), (s.Pork, 2000m));
        await SubmitAsync(s.Manager, count);

        var confirmed = await ConfirmAsync(s.Manager, count, await GetAsync(s.Manager, count));

        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        Assert.True((await confirmed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("confirmedByCounter").GetBoolean());
    }

    [Fact]
    public async Task 要求分開時_盤點的人不能自己確認_老闆可以確認()
    {
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("/api/settings", new { requireSeparateCountConfirmer = true })).StatusCode);
            var count = await StartAsync(s.Manager);
            await CountAsync(s.Manager, count, (s.Cabbage, 4900m), (s.Pork, 2000m));
            await SubmitAsync(s.Manager, count);
            var review = await GetAsync(s.Manager, count);

            Assert.Equal(HttpStatusCode.Forbidden, (await ConfirmAsync(s.Manager, count, review)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(boss, count, review)).StatusCode);
            Assert.Equal(4900m, await StockAsync(s.Manager, s.Cabbage));
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 差異超過門檻要老闆確認()
    {
        // 門檻 2%：高麗菜盤到 4500（差異 500g × 0.05 ＝ 25 元），占庫存價值 850 元的 2.9%，超過門檻
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("/api/settings", new { countVarianceApprovalPercent = 2.0m })).StatusCode);
            var count = await StartAsync(s.Manager);
            await CountAsync(s.Staff, count, (s.Cabbage, 4500m), (s.Pork, 2000m));
            await SubmitAsync(s.Staff, count);
            var review = await GetAsync(s.Manager, count);
            Assert.Equal(2.9m, review.GetProperty("variancePercent").GetDecimal());
            Assert.True(review.GetProperty("requiresOwnerApproval").GetBoolean());

            var byManager = await ConfirmAsync(s.Manager, count, review);
            Assert.Equal(HttpStatusCode.Forbidden, byManager.StatusCode);
            Assert.Contains("2.94%", (await byManager.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());   // 25 ÷ 850 ＝ 2.94%
            Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(boss, count, review)).StatusCode);
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 差異只比門檻多一點_顯示四捨五入後等於門檻_仍然要老闆確認()
    {
        // 高麗菜短少 346.8g × 0.05 ＝ 17.34 元，占 850 元的 2.04%：畫面顯示 2.0%，但已經超過門檻 2%
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("/api/settings", new { countVarianceApprovalPercent = 2.0m })).StatusCode);
            var count = await StartAsync(s.Manager);
            await CountAsync(s.Staff, count, (s.Cabbage, 4653.2m), (s.Pork, 2000m));
            await SubmitAsync(s.Staff, count);
            var review = await GetAsync(s.Manager, count);
            Assert.Equal(2.0m, review.GetProperty("variancePercent").GetDecimal());
            Assert.True(review.GetProperty("requiresOwnerApproval").GetBoolean());

            var byManager = await ConfirmAsync(s.Manager, count, review);
            Assert.Equal(HttpStatusCode.Forbidden, byManager.StatusCode);
            Assert.Contains("2.04%", (await byManager.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 系統庫存價值為0時有差異就要老闆確認_訊息說明原因()
    {
        // 系統數量 0（算不出差異 %），盤到 5：只要有差異就算超過門檻
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("/api/settings", new { countVarianceApprovalPercent = 2.0m })).StatusCode);
            var empty = await CreateIngredientAsync(boss, s.StoreId, "空的食材", 0m, 1m);
            var count = await StartAsync(s.Manager, ingredientIds: [empty]);
            await CountAsync(s.Staff, count, (empty, 5m));
            await SubmitAsync(s.Staff, count);
            var review = await GetAsync(s.Manager, count);
            Assert.Equal(JsonValueKind.Null, review.GetProperty("variancePercent").ValueKind);
            Assert.True(review.GetProperty("requiresOwnerApproval").GetBoolean());

            var byManager = await ConfirmAsync(s.Manager, count, review);
            Assert.Equal(HttpStatusCode.Forbidden, byManager.StatusCode);
            Assert.Contains("系統庫存價值為 0", (await byManager.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
            Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(boss, count, review)).StatusCode);
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 權限_員工不能開始或確認盤點_不能盤他店()
    {
        var s = await SetUpAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Staff.PostAsJsonAsync("/api/inventory-counts", new { })).StatusCode);

        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 5000m), (s.Pork, 2000m));
        await SubmitAsync(s.Staff, count);
        Assert.Equal(HttpStatusCode.Forbidden, (await ConfirmAsync(s.Staff, count, await GetAsync(s.Manager, count))).StatusCode);

        var otherStaff = await api.CreateClientAsAsync("staff1");   // 總店的員工
        Assert.Equal(HttpStatusCode.NotFound, (await otherStaff.GetAsync($"/api/inventory-counts/{count}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherStaff.PutAsJsonAsync($"/api/inventory-counts/{count}/lines",
            new { lines = new[] { new { ingredientId = s.Cabbage, countedQty = 1 } } })).StatusCode);
    }

    [Fact]
    public async Task 輸入的內容不合理回400()
    {
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);

        async Task<HttpStatusCode> Put(object body) => (await s.Staff.PutAsJsonAsync($"/api/inventory-counts/{count}/lines", body)).StatusCode;

        Assert.Equal(HttpStatusCode.BadRequest, await Put(new { lines = new[] { new { ingredientId = s.Cabbage, countedQty = -1 } } }));
        Assert.Equal(HttpStatusCode.BadRequest, await Put(new { lines = new[] { new { ingredientId = s.Cabbage, countedQty = 1.234m } } }));
        Assert.Equal(HttpStatusCode.BadRequest, await Put(new { lines = new[] { new { ingredientId = 1, countedQty = 1 } } }));   // 不在這張盤點單上
        Assert.Equal(HttpStatusCode.BadRequest, await Put(new { lines = new object?[] { null } }));
        Assert.Equal(HttpStatusCode.BadRequest,
            (await s.Manager.PostAsJsonAsync("/api/inventory-counts", new { ingredientIds = new[] { 1 } })).StatusCode);   // 他店的食材
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Manager.GetAsync("/api/inventory-counts?status=99")).StatusCode);   // 未定義的狀態（模型繫結擋下）
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Manager.GetAsync("/api/purchase-orders?status=99")).StatusCode);   // 叫貨單相同
        Assert.Equal(HttpStatusCode.BadRequest,   // 空的清單不會變成全盤
            (await s.Manager.PostAsJsonAsync("/api/inventory-counts", new { ingredientIds = Array.Empty<int>() })).StatusCode);
    }

    [Fact]
    public async Task 盤點之後出餐用掉的量超過實際數量_確認時回422_不會變成負數()
    {
        // 高麗菜只盤到 100g（差異 −4900），之後系統又讓出餐用掉 300g：確認後會是 −200，回 422
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 100m), (s.Pork, 2000m));
        await ServeAsync(s);
        await SubmitAsync(s.Staff, count);

        var confirmed = await ConfirmAsync(s.Manager, count, await GetAsync(s.Manager, count));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, confirmed.StatusCode);
        Assert.Equal(4700m, await StockAsync(s.Manager, s.Cabbage));   // 整批沒有調整
    }

    [Fact]
    public async Task 同時確認兩次_只調整一次庫存()
    {
        // 真的同時送出、重複 3 輪：盤點單在處理期間鎖住，第二次確認看到的是「已完成」
        var s = await SetUpAsync();
        var otherManager = await api.CreateClientAsAsync(s.ManagerName);
        for (var round = 0; round < 3; round++)
        {
            var stock = await StockAsync(s.Manager, s.Cabbage);
            var count = await StartAsync(s.Manager);
            await CountAsync(s.Staff, count, (s.Cabbage, stock - 10m), (s.Pork, await StockAsync(s.Manager, s.Pork)));
            await SubmitAsync(s.Staff, count);
            var review = await GetAsync(s.Manager, count);

            var results = await Task.WhenAll(ConfirmAsync(s.Manager, count, review), ConfirmAsync(otherManager, count, review));

            Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
            Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));
            Assert.Equal(stock - 10m, await StockAsync(s.Manager, s.Cabbage));
        }
    }

    [Fact]
    public async Task 用於盤點的食材不能刪除()
    {
        // 用一項沒有配方、沒有叫貨單的食材：其他「不能刪除」的規則不會先擋下
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        var onion = await CreateIngredientAsync(boss, s.StoreId, "洋蔥", 100m, 0.02m);
        var count = await StartAsync(s.Manager, ingredientIds: [onion]);

        var delete = await boss.DeleteAsync($"/api/ingredients/{onion}");

        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
        Assert.Contains("盤點", (await delete.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/cancel", new { reason = "測試" });
    }

    [Fact]
    public async Task 盲盤期間員工在食材清單與低庫存清單也看不到盤點中食材的庫存()
    {
        // 盤點表不顯示系統數量還不夠：食材清單、低庫存清單也有庫存（建議叫貨量能反推），照抄就失去盲盤的意義
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        await SetStockLevelsAsync(boss, s.Pork, safetyStock: 3000m, maxStockQty: 5000m);   // 豬肉 2000 低於安全庫存，會出現在低庫存清單
        var count = await StartAsync(s.Manager, ingredientIds: [s.Pork]);

        var staffPork = await IngredientAsync(s.Staff, s.Pork);
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null, true), (staffPork.GetProperty("stock").ValueKind,
            staffPork.GetProperty("suggestedOrderQty").ValueKind, staffPork.GetProperty("stockHiddenForCount").GetBoolean()));
        Assert.False(staffPork.GetProperty("belowSafetyStock").GetBoolean());   // 也不透露「低於安全庫存」
        var listed = (await s.Staff.GetFromJsonAsync<JsonElement>("/api/ingredients")).EnumerateArray()
            .Single(i => i.GetProperty("id").GetInt32() == s.Pork);
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("stock").ValueKind);
        Assert.Equal(5000m, await StockAsync(s.Staff, s.Cabbage));   // 不在盤點單上的食材照常顯示
        static bool Lists(JsonElement report, int id) => report.EnumerateArray().Any(r => r.GetProperty("ingredientId").GetInt32() == id);
        Assert.False(Lists(await s.Staff.GetFromJsonAsync<JsonElement>("/api/reports/low-stock"), s.Pork));   // 員工的低庫存清單不列出
        Assert.True(Lists(await s.Manager.GetFromJsonAsync<JsonElement>("/api/reports/low-stock"), s.Pork));  // 店長的照常列出

        // 出餐、登記損耗超過庫存時的錯誤也不透露盤點中食材的庫存（否則出一筆很大的量就能問出來）
        var serve = await s.Staff.PostAsJsonAsync($"/api/products/{s.Product}/serve", new { quantity = 100 });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, serve.StatusCode);
        var shortages = (await serve.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("shortages").EnumerateArray().ToList();
        Assert.Equal(JsonValueKind.Null, shortages.Single(x => x.GetProperty("ingredientId").GetInt32() == s.Pork).GetProperty("available").ValueKind);
        Assert.Equal(5000m, shortages.Single(x => x.GetProperty("ingredientId").GetInt32() == s.Cabbage).GetProperty("available").GetDecimal());
        var waste = await s.Staff.PostAsJsonAsync("/api/waste", new { lines = new[] { new { ingredientId = s.Pork, quantity = 99999m, reason = "Expired" } } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, waste.StatusCode);
        var wasteMessage = (await waste.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString()!;
        Assert.Contains("盤點中，不顯示庫存", wasteMessage);
        Assert.DoesNotContain("2000", wasteMessage);

        // 確認的人（店長）看得到。送出之後（待確認）員工仍然看不到數字（退回重盤後要再盤，看到就能照抄），
        // 但恢復「低於安全庫存」與低庫存清單（不含數字）：連鎖的大差異要等老闆確認，可能等上好幾天，現場仍要知道該補什麼
        Assert.Equal(2000m, await StockAsync(s.Manager, s.Pork));
        await CountAsync(s.Staff, count, (s.Pork, 1990m));
        await SubmitAsync(s.Staff, count);
        var submitted = await IngredientAsync(s.Staff, s.Pork);
        Assert.Equal((JsonValueKind.Null, true), (submitted.GetProperty("stock").ValueKind, submitted.GetProperty("belowSafetyStock").GetBoolean()));
        var lowRow = (await s.Staff.GetFromJsonAsync<JsonElement>("/api/reports/low-stock")).EnumerateArray()
            .Single(r => r.GetProperty("ingredientId").GetInt32() == s.Pork);
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (lowRow.GetProperty("stock").ValueKind, lowRow.GetProperty("suggestedOrderQty").ValueKind));

        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(s.Manager, count, await GetAsync(s.Manager, count))).StatusCode);
        Assert.Equal(1990m, await StockAsync(s.Staff, s.Pork));
    }

    [Fact]
    public async Task 盤點中的食材不能手動調整庫存_其他欄位可以改()
    {
        // 確認時是「目前庫存 ＋ 差異」：輸入之後手動改成盤點數量，差異會被算兩次（2000 → 盤到 1900，手動改成 1900，確認後變 1800）
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        var count = await StartAsync(s.Manager, ingredientIds: [s.Pork]);
        await CountAsync(s.Staff, count, (s.Pork, 1900m));

        var adjust = await UpdateIngredientAsync(boss, s.Pork, stock: 1900m, safetyStock: 0m);
        Assert.Equal(HttpStatusCode.Conflict, adjust.StatusCode);
        Assert.Contains("正在盤點", (await adjust.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());

        // 不改庫存的修改（例如安全庫存）照常可以
        Assert.Equal(HttpStatusCode.OK, (await UpdateIngredientAsync(boss, s.Pork, stock: 2000m, safetyStock: 500m)).StatusCode);

        await SubmitAsync(s.Staff, count);
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(s.Manager, count, await GetAsync(s.Manager, count))).StatusCode);
        Assert.Equal(1900m, await StockAsync(s.Manager, s.Pork));
        // 盤點完成後可以手動調整
        Assert.Equal(HttpStatusCode.OK, (await UpdateIngredientAsync(boss, s.Pork, stock: 1950m, safetyStock: 500m)).StatusCode);
    }

    [Fact]
    public async Task 盤點差異列在食材消耗報表_各欄相加等於庫存變化()
    {
        // 高麗菜：期初 5000（建立時的調整紀錄）、出餐 300、盤點短少 100 → 4600
        var s = await SetUpAsync();
        await ServeAsync(s);
        var count = await StartAsync(s.Manager, ingredientIds: [s.Cabbage]);
        await CountAsync(s.Staff, count, (s.Cabbage, 4600m));
        await SubmitAsync(s.Staff, count);
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(s.Manager, count, await GetAsync(s.Manager, count))).StatusCode);

        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8)).ToString("yyyy-MM-dd");
        var row = (await s.Manager.GetFromJsonAsync<JsonElement>($"/api/reports/consumption?from={today}&to={today}")).EnumerateArray()
            .Single(r => r.GetProperty("ingredientId").GetInt32() == s.Cabbage);
        decimal D(string name) => row.GetProperty(name).GetDecimal();

        Assert.Equal((-100m, -5m), (D("countVarianceQty"), D("countVarianceCost")));
        Assert.Equal(4600m, D("receivedQty") - D("theoreticalUsage") - D("wastedQty") + D("adjustedQty") + D("countVarianceQty"));
    }

    [Fact]
    public async Task 只出現在已取消且沒數過的盤點單上的食材可以刪除_數過的不行()
    {
        // 建錯一項食材，開始盤點後發現、取消：這項食材要能刪除（否則全盤一次會把門市所有食材鎖死）
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        var wrong = await CreateIngredientAsync(boss, s.StoreId, "建錯的食材", 0m, 0m);
        var counted = await CreateIngredientAsync(boss, s.StoreId, "數過的食材", 10m, 0m);
        var count = await StartAsync(s.Manager, ingredientIds: [wrong, counted]);
        await CountAsync(s.Staff, count, (counted, 10m));
        Assert.Equal(HttpStatusCode.OK, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/cancel", new { reason = "食材建錯了" })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await boss.DeleteAsync($"/api/ingredients/{wrong}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await boss.DeleteAsync($"/api/ingredients/{counted}")).StatusCode);   // 數過的是紀錄
        Assert.Equal(1, (await GetAsync(s.Manager, count)).GetProperty("lineCount").GetInt32());              // 盤點單只剩數過的那一項
    }

    [Fact]
    public async Task 開啟盤點管控時店長不能手動調整庫存_只能透過盤點()
    {
        // 否則店長可以取消超過門檻的盤點、再手動改成盤點數量，老闆沒經手，差異也不會記成「盤點差異」
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        var own = await CreateStoreIngredientAsync(s.Manager, "店長的食材", 100m);   // 店長自己建立（不是總部管理的食材）
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await UpdateAsManagerAsync(s.Manager, own, stock: 90m, safetyStock: 0m)).StatusCode);   // 沒開管控：可以

            Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("/api/settings", new { countVarianceApprovalPercent = 2.0m })).StatusCode);
            var blocked = await UpdateAsManagerAsync(s.Manager, own, stock: 80m, safetyStock: 0m);
            Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
            Assert.Contains("盤點管控", (await blocked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
            Assert.Equal(HttpStatusCode.OK, (await UpdateAsManagerAsync(s.Manager, own, stock: 90m, safetyStock: 10m)).StatusCode);   // 不改庫存可以
            Assert.Equal(HttpStatusCode.OK, (await UpdateIngredientAsync(boss, own, stock: 80m, safetyStock: 10m)).StatusCode);       // 老闆可以

            Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("/api/settings", new { countVarianceApprovalPercent = 0m, requireSeparateCountConfirmer = true })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await UpdateAsManagerAsync(s.Manager, own, stock: 70m, safetyStock: 10m)).StatusCode);   // 分開確認也算管控
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 沒有設定單價的食材有差異_開啟門檻時要老闆確認()
    {
        // 單價 0 時差異金額是 0，金額門檻看不到：系統 100、盤到 20，短少 80% 也不會被擋
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        var unpriced = await CreateStoreIngredientAsync(s.Manager, "沒定價的食材", 100m);
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("/api/settings", new { countVarianceApprovalPercent = 2.0m })).StatusCode);
            var count = await StartAsync(s.Manager, ingredientIds: [unpriced, s.Pork]);
            await CountAsync(s.Staff, count, (unpriced, 20m), (s.Pork, 2000m));
            await SubmitAsync(s.Staff, count);
            var review = await GetAsync(s.Manager, count);
            Assert.Equal(0m, review.GetProperty("variancePercent").GetDecimal());
            Assert.True(review.GetProperty("requiresOwnerApproval").GetBoolean());

            var byManager = await ConfirmAsync(s.Manager, count, review);
            Assert.Equal(HttpStatusCode.Forbidden, byManager.StatusCode);
            Assert.Contains("沒有設定單價", (await byManager.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
            Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(boss, count, review)).StatusCode);
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 實際盤點時間略早於開始盤點也不行_不會偷偷改成開始的時間()
    {
        // 改成開始的時間，快照就會用錯時間點的庫存；早於開始的時間一律拒絕，請使用者確認裝置的時間
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        var startedAt = (await GetAsync(s.Manager, count)).GetProperty("started").GetProperty("at").GetDateTimeOffset();

        var response = await s.Staff.PutAsJsonAsync($"/api/inventory-counts/{count}/lines",
            new { lines = new[] { new { ingredientId = s.Cabbage, countedQty = 5000m, countedAt = startedAt.AddMinutes(-2) } } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("裝置的時間", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
    }

    [Fact]
    public async Task 退回重盤後數到一樣的數量_也要重新取快照()
    {
        // 盤到 4000（快照 5000）送出 → 退回 → 出餐用掉 300（系統 4700）→ 重盤一樣是 4000：
        // 快照要更新成 4700（差異 −700）；沿用舊快照的話差異 −1000，確認後庫存 3700，實物其實是 4000
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 4000m), (s.Pork, 2000m));
        await SubmitAsync(s.Staff, count);
        Assert.Equal(HttpStatusCode.OK, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/return", new { reason = "再數一次", recountIngredientIds = new[] { s.Cabbage } })).StatusCode);
        await ServeAsync(s);
        await CountAsync(s.Staff, count, (s.Cabbage, 4000m));
        await SubmitAsync(s.Staff, count);

        var review = await GetAsync(s.Manager, count);
        Assert.Equal((4700m, -700m), (Line(review, s.Cabbage).GetProperty("systemQty").GetDecimal(), Line(review, s.Cabbage).GetProperty("varianceQty").GetDecimal()));
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(s.Manager, count, review)).StatusCode);
        Assert.Equal(4000m, await StockAsync(s.Manager, s.Cabbage));
    }

    [Fact]
    public async Task 差異超過門檻的單只有老闆能取消_店長不能取消後重開避開老闆()
    {
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("/api/settings", new { countVarianceApprovalPercent = 2.0m })).StatusCode);
            var count = await StartAsync(s.Manager);
            await CountAsync(s.Staff, count, (s.Cabbage, 4500m), (s.Pork, 2000m));   // 差異 2.94%
            await SubmitAsync(s.Staff, count);

            var byManager = await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/cancel", new { reason = "重開" });
            Assert.Equal(HttpStatusCode.Forbidden, byManager.StatusCode);
            Assert.Contains("只有老闆能取消", (await byManager.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
            // 店長可以退回重盤（數字有疑問時的正常做法）；重盤後差異變小，取消仍然要老闆（送出時超過門檻的標記不會解除）
            Assert.Equal(HttpStatusCode.OK, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/return", new { reason = "再數一次", recountIngredientIds = new[] { s.Cabbage } })).StatusCode);
            await CountAsync(s.Staff, count, (s.Cabbage, 4990m));
            await SubmitAsync(s.Staff, count);
            Assert.Equal(HttpStatusCode.Forbidden, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/cancel", new { reason = "改天再盤" })).StatusCode);

            // 有設門檻（盤點管控）時，已經輸入數量的單，就算差異很小，取消（丟掉盤點資料）也要老闆；還沒輸入任何數量的單，店長可以取消
            Assert.Equal(HttpStatusCode.OK, (await boss.PostAsJsonAsync($"/api/inventory-counts/{count}/cancel", new { reason = "老闆取消" })).StatusCode);
            var small = await StartAsync(s.Manager);
            await CountAsync(s.Staff, small, (s.Cabbage, 4990m), (s.Pork, 2000m));   // 差異 0.06%
            await SubmitAsync(s.Staff, small);
            Assert.Equal(HttpStatusCode.Forbidden, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{small}/cancel", new { reason = "改天再盤" })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await boss.PostAsJsonAsync($"/api/inventory-counts/{small}/cancel", new { reason = "老闆取消" })).StatusCode);
            var empty = await StartAsync(s.Manager);
            Assert.Equal(HttpStatusCode.OK, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{empty}/cancel", new { reason = "開錯了" })).StatusCode);

            var flagged = await StartAsync(s.Manager);
            await CountAsync(s.Staff, flagged, (s.Cabbage, 4500m), (s.Pork, 2000m));
            await SubmitAsync(s.Staff, flagged);
            Assert.Equal(HttpStatusCode.OK, (await boss.PostAsJsonAsync($"/api/inventory-counts/{flagged}/cancel", new { reason = "老闆決定重盤" })).StatusCode);
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 快照之後才寫入但時間早於盤點的異動_送出時補進系統數量()
    {
        // 出餐在 T−1 秒開始，被盤點鎖住，等盤點寫完才改庫存、寫紀錄（紀錄時間 T−1 秒，早於盤點時間 T）：
        // 快照沒有它（5000），實物已經少了。送出時補進快照（4700），差異才不會多算 300
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 4600m), (s.Pork, 2000m));
        await using (var ctx = db.CreateContext())
        {
            var line = await ctx.InventoryCountLines.SingleAsync(l => l.InventoryCountId == count && l.IngredientId == s.Cabbage);
            Assert.Equal(5000m, line.SystemQty);
            ctx.StockLogs.Add(new Models.StockLog
            {
                IngredientId = s.Cabbage, Change = -300m, UnitCost = 0.05m, Reason = "被盤點鎖住的出餐", CreatedAt = line.CountedAt!.Value.AddSeconds(-1),
            });
            await ctx.Ingredients.Where(i => i.Id == s.Cabbage).ExecuteUpdateAsync(x => x.SetProperty(i => i.Stock, i => i.Stock - 300m));
            await ctx.SaveChangesAsync();
        }

        await SubmitAsync(s.Staff, count);
        await SubmitAgainIsRejectedAsync(s, count);
        var review = await GetAsync(s.Manager, count);
        Assert.Equal((4700m, -100m), (Line(review, s.Cabbage).GetProperty("systemQty").GetDecimal(), Line(review, s.Cabbage).GetProperty("varianceQty").GetDecimal()));
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(s.Manager, count, review)).StatusCode);
        Assert.Equal(4600m, await StockAsync(s.Manager, s.Cabbage));   // 4700 − 100，不是 4700 − 400
    }

    [Fact]
    public async Task 送出之後才補到的異動_確認時補上並要求重新檢視()
    {
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 4600m), (s.Pork, 2000m));
        await SubmitAsync(s.Staff, count);
        var stale = await GetAsync(s.Manager, count);
        await using (var ctx = db.CreateContext())
        {
            var line = await ctx.InventoryCountLines.SingleAsync(l => l.InventoryCountId == count && l.IngredientId == s.Cabbage);
            ctx.StockLogs.Add(new Models.StockLog
            {
                IngredientId = s.Cabbage, Change = -300m, UnitCost = 0.05m, Reason = "很晚才提交的出餐", CreatedAt = line.CountedAt!.Value.AddSeconds(-1),
            });
            await ctx.Ingredients.Where(i => i.Id == s.Cabbage).ExecuteUpdateAsync(x => x.SetProperty(i => i.Stock, i => i.Stock - 300m));
            await ctx.SaveChangesAsync();
        }

        var first = await ConfirmAsync(s.Manager, count, stale);
        Assert.Equal(HttpStatusCode.Conflict, first.StatusCode);
        Assert.Contains("請重新整理", (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await ConfirmAsync(s.Manager, count, stale)).StatusCode);   // 版本號已前進：拿舊畫面重送也不行
        var refreshed = await GetAsync(s.Manager, count);
        Assert.Equal(4700m, Line(refreshed, s.Cabbage).GetProperty("systemQty").GetDecimal());   // 已補上並保存
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(s.Manager, count, refreshed)).StatusCode);   // 不會一直補、一直 409
        Assert.Equal(4600m, await StockAsync(s.Manager, s.Cabbage));
    }

    [Fact]
    public async Task 退回之後再取消一樣要老闆_連鎖模式老闆可以取消()
    {
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            // 連鎖：老闆不參與日常作業、門檻 2%、盤點與確認分開
            Assert.Equal(HttpStatusCode.OK, (await boss.PostAsJsonAsync("/api/settings/preset", new { scale = "Chain", businessType = "FullService" })).StatusCode);
            var count = await StartAsync(s.Manager);
            await CountAsync(s.Staff, count, (s.Cabbage, 4500m), (s.Pork, 2000m));   // 差異 2.94%
            await SubmitAsync(s.Staff, count);
            Assert.Equal(HttpStatusCode.OK, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/return", new { reason = "再數一次", recountIngredientIds = new[] { s.Cabbage } })).StatusCode);

            var afterReturn = await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/cancel", new { reason = "繞過老闆" });
            Assert.Equal(HttpStatusCode.Forbidden, afterReturn.StatusCode);   // 送出時超過門檻的標記不會因為退回而解除，一樣只有老闆能取消
            Assert.Equal(HttpStatusCode.OK, (await boss.PostAsJsonAsync($"/api/inventory-counts/{count}/cancel", new { reason = "老闆決定重盤" })).StatusCode);
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 退回重盤之後_實際盤點時間不能早於退回的時間()
    {
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 4000m), (s.Pork, 2000m));
        await SubmitAsync(s.Staff, count);
        var returned = await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/return", new { reason = "再數一次" });
        Assert.Equal(HttpStatusCode.OK, returned.StatusCode);
        var startedAt = (await returned.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("started").GetProperty("at").GetDateTimeOffset();

        // 開始盤點之後、退回之前的時間（超過 5 分鐘的誤差）：退回之前數的不算重盤
        await using (var ctx = db.CreateContext())
            await ctx.InventoryCounts.Where(c => c.Id == count).ExecuteUpdateAsync(x => x.SetProperty(c => c.ReturnedAt, c => c.StartedAt.AddMinutes(30)));
        // 開始之後 1 分鐘、退回之前的時間
        var rejected = await s.Staff.PutAsJsonAsync($"/api/inventory-counts/{count}/lines",
            new { lines = new[] { new { ingredientId = s.Cabbage, countedQty = 4000m, countedAt = startedAt.AddMinutes(1) } } });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
    }

    [Fact]
    public async Task 送出時超過門檻_退回後把差異改成0_仍然要老闆確認()
    {
        // 否則店長可以退回、照食材清單上的庫存把數量改成一樣，差異歸零後自己確認，老闆不會知道有過短少
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("/api/settings", new { countVarianceApprovalPercent = 2.0m })).StatusCode);
            var count = await StartAsync(s.Manager);
            await CountAsync(s.Staff, count, (s.Cabbage, 4000m), (s.Pork, 2000m));   // 差異 5.9%
            await SubmitAsync(s.Staff, count);
            Assert.Equal(HttpStatusCode.OK, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/return", new { reason = "再數一次", recountIngredientIds = new[] { s.Cabbage } })).StatusCode);
            await CountAsync(s.Staff, count, (s.Cabbage, 5000m));
            await SubmitAsync(s.Staff, count);

            var review = await GetAsync(s.Manager, count);
            Assert.Equal(0m, review.GetProperty("variancePercent").GetDecimal());
            Assert.True(review.GetProperty("requiresOwnerApproval").GetBoolean());
            var byManager = await ConfirmAsync(s.Manager, count, review);
            Assert.Equal(HttpStatusCode.Forbidden, byManager.StatusCode);
            Assert.Contains("差異曾超過門檻", (await byManager.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
            Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(boss, count, review)).StatusCode);
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 盤點與確認分開_輸入過的人被別人重新輸入覆蓋後_仍然不能自己確認()
    {
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("/api/settings", new { requireSeparateCountConfirmer = true })).StatusCode);
            var count = await StartAsync(s.Manager);
            await CountAsync(s.Manager, count, (s.Cabbage, 4990m), (s.Pork, 2000m));
            // 員工帶上實際盤點時間重新輸入一樣的數量（一定會更新），每一項的輸入者都變成員工，再由員工送出
            var now = DateTimeOffset.UtcNow;
            var overwrite = await s.Staff.PutAsJsonAsync($"/api/inventory-counts/{count}/lines", new
            {
                lines = new[] { new { ingredientId = s.Cabbage, countedQty = 4990m, countedAt = now }, new { ingredientId = s.Pork, countedQty = 2000m, countedAt = now } },
            });
            Assert.True(overwrite.IsSuccessStatusCode, await overwrite.Content.ReadAsStringAsync());
            await SubmitAsync(s.Staff, count);

            Assert.Equal(HttpStatusCode.Forbidden, (await ConfirmAsync(s.Manager, count, await GetAsync(s.Manager, count))).StatusCode);
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 退回重盤時要重盤的品項會清空_沒有重新輸入不能送出_其他品項保留()
    {
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 4000m), (s.Pork, 2000m));
        await SubmitAsync(s.Staff, count);
        Assert.Equal(HttpStatusCode.OK, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/return", new { reason = "再數一次" })).StatusCode);

        // 沒指定品項＝全部重盤：所有品項清空，直接送出會列出還沒盤的
        var unchanged = await s.Staff.PostAsJsonAsync($"/api/inventory-counts/{count}/submit", new { });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unchanged.StatusCode);
        Assert.Contains("沒有盤", (await unchanged.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        await CountAsync(s.Staff, count, (s.Cabbage, 4100m), (s.Pork, 2000m));
        await SubmitAsync(s.Staff, count);

        // 只重盤高麗菜：豬肉保留原本的數量與快照；整張重送時豬肉數量沒變，不會被當成重盤
        Assert.Equal(HttpStatusCode.OK, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/return",
            new { reason = "高麗菜再數一次", recountIngredientIds = new[] { s.Cabbage } })).StatusCode);
        var sheet = await GetAsync(s.Staff, count);
        Assert.Equal(JsonValueKind.Null, Line(sheet, s.Cabbage).GetProperty("countedQty").ValueKind);
        Assert.Equal(2000m, Line(sheet, s.Pork).GetProperty("countedQty").GetDecimal());
        await ServeAsync(s);   // 退回之後出餐：豬肉系統 1900，但豬肉不是重盤的品項，快照維持 2000
        await CountAsync(s.Staff, count, (s.Cabbage, 3800m), (s.Pork, 2000m));
        await SubmitAsync(s.Staff, count);
        Assert.Equal(2000m, Line(await GetAsync(s.Manager, count), s.Pork).GetProperty("systemQty").GetDecimal());
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/return",
            new { reason = "不在單上", recountIngredientIds = new[] { 999_999 } })).StatusCode);
    }

    [Fact]
    public async Task 退回或取消的原因只有空白回400()
    {
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/cancel", new { reason = "   " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/return", new { reason = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/cancel", new { reason = "測試" })).StatusCode);
    }

    [Fact]
    public async Task 退回重盤記下是誰_什麼時候退回()
    {
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 4000m), (s.Pork, 2000m));
        await SubmitAsync(s.Staff, count);
        Assert.Equal(HttpStatusCode.OK, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/return", new { reason = "再數一次" })).StatusCode);

        await using var ctx = db.CreateContext();
        var saved = await ctx.InventoryCounts.SingleAsync(c => c.Id == count);
        var manager = await ctx.Users.SingleAsync(u => u.Username == s.ManagerName);
        Assert.Equal(manager.Id, saved.ReturnedByUserId);
        Assert.NotNull(saved.ReturnedAt);
    }

    [Fact]
    public async Task 老闆把門檻改成0後_送出時超過門檻的標記不再要求老闆()
    {
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("/api/settings", new { countVarianceApprovalPercent = 2.0m })).StatusCode);
            var count = await StartAsync(s.Manager);
            await CountAsync(s.Staff, count, (s.Cabbage, 4000m), (s.Pork, 2000m));
            await SubmitAsync(s.Staff, count);
            Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("/api/settings", new { countVarianceApprovalPercent = 0m })).StatusCode);

            Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(s.Manager, count, await GetAsync(s.Manager, count))).StatusCode);
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 盤點之後才發生的異動正在寫入_不影響送出()
    {
        // 門市很忙時一直有出餐在寫入；只有「時間不晚於實際盤點時間」的異動需要補進快照，其他的不用等
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 4600m), (s.Pork, 2000m));

        await using var other = db.CreateContext();
        await using var pending = await other.Database.BeginTransactionAsync();
        other.StockLogs.Add(new Models.StockLog { IngredientId = s.Cabbage, Change = -300m, UnitCost = 0.05m, Reason = "盤點之後的出餐", CreatedAt = DateTime.UtcNow.AddMinutes(1) });
        await other.SaveChangesAsync();

        var submit = await s.Staff.PostAsJsonAsync($"/api/inventory-counts/{count}/submit", new { });
        await pending.RollbackAsync();
        Assert.Equal(HttpStatusCode.OK, submit.StatusCode);
    }

    [Fact]
    public async Task 實際盤點時間沒有寫明時區回400()
    {
        // 沒有時區的時間會被當成伺服器的本機時區（開發機 +08:00、容器 UTC，差 8 小時），一律要求寫明
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        async Task<HttpStatusCode> Put(string countedAt) => (await s.Staff.PutAsync($"/api/inventory-counts/{count}/lines",
            new StringContent($$"""{ "lines": [ { "ingredientId": {{s.Cabbage}}, "countedQty": 5000, "countedAt": "{{countedAt}}" } ] }""",
                System.Text.Encoding.UTF8, "application/json"))).StatusCode;

        await Task.Delay(1100);   // 時間只到秒：等超過 1 秒，截掉小數後才不會早於開始盤點（未來的時間一律拒絕）
        Assert.Equal(HttpStatusCode.BadRequest, await Put(DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-ddTHH:mm:ss")));   // 台灣時間、沒有時區
        Assert.Equal(HttpStatusCode.BadRequest, await Put(" " + DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-ddTHH:mm:ss")));   // 前面多一個空白也不能矇混
        Assert.Equal(HttpStatusCode.OK, await Put(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-ddTHH:mm:sszzz")));
        Assert.Equal(HttpStatusCode.OK, await Put(DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm:ss'Z'")));   // 空白分隔也可以（RFC 3339）
    }

    [Fact]
    public async Task 所有改庫存的操作都先鎖食材再寫異動紀錄_被盤點的鎖擋住時還沒有寫入紀錄()
    {
        // 盤點取快照時鎖住食材（UPDLOCK），讀庫存與異動紀錄。所有改庫存的操作都「先改食材、再寫紀錄」時：
        // 被擋住的操作一定還沒寫紀錄（不會有「紀錄寫了、庫存還沒改」的狀態），之後寫的紀錄 Id 也一定比快照時看到的大，
        // 送出時補得到。出餐、損耗、收貨、確認盤點都要符合，任何一個改成「先寫紀錄」，這個測試就會失敗
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");

        var order = await (await s.Manager.PostAsJsonAsync("/api/purchase-orders",
            new { lines = new[] { new { ingredientId = s.Cabbage, quantity = 100m } } })).Content.ReadFromJsonAsync<JsonElement>();
        var approved = await (await boss.PostAsJsonAsync($"/api/purchase-orders/{order.GetProperty("id").GetInt32()}/approve",
            new { rowVersion = order.GetProperty("rowVersion").GetString() })).Content.ReadFromJsonAsync<JsonElement>();
        var count = await StartAsync(s.Manager, ingredientIds: [s.Cabbage]);
        await CountAsync(s.Staff, count, (s.Cabbage, 4000m));
        await SubmitAsync(s.Staff, count);
        var review = await GetAsync(s.Manager, count);

        var operations = new (string Name, Func<Task<HttpResponseMessage>> Run)[]
        {
            ("出餐", () => s.Staff.PostAsJsonAsync($"/api/products/{s.Product}/serve", new { quantity = 1 })),
            ("損耗", () => s.Staff.PostAsJsonAsync("/api/waste", new { lines = new[] { new { ingredientId = s.Cabbage, quantity = 10m, reason = "Expired" } } })),
            ("收貨", () => s.Staff.PostAsJsonAsync($"/api/purchase-orders/{approved.GetProperty("id").GetInt32()}/receipts", new
            {
                rowVersion = approved.GetProperty("rowVersion").GetString(),
                lines = new[] { new { ingredientId = s.Cabbage, acceptedQty = 100m, rejectedQty = 0m } },
            })),
            ("確認盤點", () => ConfirmAsync(s.Manager, count, review)),
        };
        foreach (var (name, run) in operations)
        {
            await using var locker = db.CreateContext();
            await using var held = await locker.Database.BeginTransactionAsync();
            await locker.Database.ExecuteSqlAsync($"SELECT Id FROM Ingredients WITH (UPDLOCK, ROWLOCK, INDEX(PK_Ingredients)) WHERE Id = {s.Cabbage}");
            var before = await LogCountNoLockAsync(s.Cabbage);

            var call = run();
            await Task.Delay(1500);   // 讓操作跑到被鎖擋住的地方
            var whileBlocked = await LogCountNoLockAsync(s.Cabbage);
            await held.CommitAsync();
            var response = await call;

            Assert.True(response.IsSuccessStatusCode, $"{name}：{await response.Content.ReadAsStringAsync()}");
            Assert.True(before == whileBlocked, $"{name}：被食材的鎖擋住時已經寫入異動紀錄（應該先改食材、再寫紀錄）");
        }
    }

    [Fact]
    public async Task 整張表連同原本的時間一起重送_沒改的品項不更新_部分退回後也存得進去()
    {
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 4000m), (s.Pork, 2000m));
        await SubmitAsync(s.Staff, count);
        Assert.Equal(HttpStatusCode.OK, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/return",
            new { reason = "豬肉再數一次", recountIngredientIds = new[] { s.Pork } })).StatusCode);

        // 前端把 GET 拿到的整張表送回來：高麗菜帶著原本的數量與時間（早於退回），豬肉是新數字
        var sheet = await GetAsync(s.Manager, count);
        var cabbageAt = Line(sheet, s.Cabbage).GetProperty("countedAt").GetDateTimeOffset();
        var response = await s.Manager.PutAsJsonAsync($"/api/inventory-counts/{count}/lines", new
        {
            lines = new object[] { new { ingredientId = s.Cabbage, countedQty = 4000m, countedAt = cabbageAt }, new { ingredientId = s.Pork, countedQty = 1950m } },
        });

        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var cabbage = Line(await response.Content.ReadFromJsonAsync<JsonElement>(), s.Cabbage);
        Assert.NotEqual(s.ManagerName, cabbage.GetProperty("countedBy").GetString());   // 輸入者沒有被換成重送的人
        Assert.Equal(cabbageAt, cabbage.GetProperty("countedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task 送出時補快照會等正在寫紀錄的異動提交_不會跳過它()
    {
        // 出餐在盤點時間之前開始，被盤點的鎖擋住；盤點一提交，出餐就改庫存、寫紀錄，但還沒提交。
        // 這時送出：補快照要先鎖住食材，等出餐提交後才讀紀錄，否則會跳過這筆，確認後差異多算一次
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 4600m), (s.Pork, 2000m));

        await using var serving = db.CreateContext();
        await using var pending = await serving.Database.BeginTransactionAsync();
        var countedAt = (await serving.InventoryCountLines.SingleAsync(l => l.InventoryCountId == count && l.IngredientId == s.Cabbage)).CountedAt!.Value;
        await serving.Ingredients.Where(i => i.Id == s.Cabbage).ExecuteUpdateAsync(x => x.SetProperty(i => i.Stock, i => i.Stock - 300m));   // 先改庫存
        serving.StockLogs.Add(new Models.StockLog { IngredientId = s.Cabbage, Change = -300m, UnitCost = 0.05m, Reason = "被盤點鎖住的出餐", CreatedAt = countedAt.AddSeconds(-1) });
        await serving.SaveChangesAsync();   // 再寫紀錄，還沒提交

        var submit = s.Staff.PostAsJsonAsync($"/api/inventory-counts/{count}/submit", new { });
        await Task.Delay(1500);
        Assert.False(submit.IsCompleted);   // 送出在等食材的鎖
        await pending.CommitAsync();
        Assert.Equal(HttpStatusCode.OK, (await submit).StatusCode);

        Assert.Equal(4700m, Line(await GetAsync(s.Manager, count), s.Cabbage).GetProperty("systemQty").GetDecimal());
    }

    [Fact]
    public async Task 部分退回後_保留的品項修正數量時可以帶回原本的時間()
    {
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 4000m), (s.Pork, 2000m));
        await SubmitAsync(s.Staff, count);
        var porkAt = Line(await GetAsync(s.Manager, count), s.Pork).GetProperty("countedAt").GetDateTimeOffset();
        Assert.Equal(HttpStatusCode.OK, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/return",
            new { reason = "高麗菜再數一次", recountIngredientIds = new[] { s.Cabbage } })).StatusCode);

        // 豬肉沒有要重盤，但發現打錯了：帶回原本數的時間（早於退回）修正數量
        var fix = await s.Staff.PutAsJsonAsync($"/api/inventory-counts/{count}/lines",
            new { lines = new[] { new { ingredientId = s.Pork, countedQty = 1990m, countedAt = porkAt } } });
        Assert.True(fix.IsSuccessStatusCode, await fix.Content.ReadAsStringAsync());
        // 要重盤的高麗菜不能帶退回之前的時間
        var cabbage = await s.Staff.PutAsJsonAsync($"/api/inventory-counts/{count}/lines",
            new { lines = new[] { new { ingredientId = s.Cabbage, countedQty = 4100m, countedAt = porkAt } } });
        Assert.Equal(HttpStatusCode.BadRequest, cabbage.StatusCode);
    }

    [Fact]
    public async Task 取消的盤點單_確認的人事後仍然看得到當時的差異()
    {
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 4900m), (s.Pork, 2000m));
        await SubmitAsync(s.Staff, count);
        Assert.Equal(HttpStatusCode.OK, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/cancel", new { reason = "改天再盤" })).StatusCode);

        var cancelled = await GetAsync(s.Manager, count);
        Assert.Equal(-100m, Line(cancelled, s.Cabbage).GetProperty("varianceQty").GetDecimal());
        Assert.Equal(JsonValueKind.Null, Line(await GetAsync(s.Staff, count), s.Cabbage).GetProperty("systemQty").ValueKind);   // 員工仍然看不到
    }

    [Fact]
    public async Task 兩項都沒填食材時_只回報沒填_不會誤報重複()
    {
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        var response = await s.Staff.PutAsJsonAsync($"/api/inventory-counts/{count}/lines",
            new { lines = new object[] { new { countedQty = 1 }, new { countedQty = 2 } } });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain("出現兩次", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task 有設門檻時改了別人輸入的數量_要老闆確認()
    {
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("/api/settings", new { countVarianceApprovalPercent = 2.0m })).StatusCode);
            var count = await StartAsync(s.Manager);
            await CountAsync(s.Staff, count, (s.Cabbage, 4000m));                      // 員工盤到短少 1000g（還沒送出）
            await CountAsync(s.Manager, count, (s.Cabbage, 5000m), (s.Pork, 2000m));   // 店長照系統庫存改掉，差異歸零
            await SubmitAsync(s.Manager, count);

            var confirm = await ConfirmAsync(s.Manager, count, await GetAsync(s.Manager, count));   // 差異 0%，但改過別人輸入的數量
            Assert.Equal(HttpStatusCode.Forbidden, confirm.StatusCode);
            Assert.Contains("改過別人輸入的數量", (await confirm.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
            Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(boss, count, await GetAsync(boss, count))).StatusCode);
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 只數了幾項就超過門檻_不會永久標成要老闆_全單差異小時店長可以確認()
    {
        // 用已數品項算 % 會誤判（分母只有幾項）：盤點中不依 % 標記，送出時才用全單判斷
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("/api/settings", new { countVarianceApprovalPercent = 2.0m })).StatusCode);
            var count = await StartAsync(s.Manager);
            await CountAsync(s.Staff, count, (s.Cabbage, 4850m));   // 只看高麗菜：短少 7.5 元 / 250 元 = 3%（已數品項）
            await CountAsync(s.Staff, count, (s.Pork, 2000m));      // 全單：7.5 / 850 = 0.88%
            await SubmitAsync(s.Staff, count);
            Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(s.Manager, count, await GetAsync(s.Manager, count))).StatusCode);
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 別人整張重送一樣的數量_帶自己的時間_不會換掉原本的快照與輸入者()
    {
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("/api/settings", new { countVarianceApprovalPercent = 2.0m })).StatusCode);
            var count = await StartAsync(s.Manager);
            await CountAsync(s.Staff, count, (s.Cabbage, 4990m), (s.Pork, 2000m));
            await Task.Delay(50);
            var resent = await s.Manager.PutAsJsonAsync($"/api/inventory-counts/{count}/lines", new
            {
                lines = new[] { new { ingredientId = s.Cabbage, countedQty = 4990m, countedAt = DateTimeOffset.UtcNow.AddMilliseconds(-10) } },
            });
            Assert.True(resent.IsSuccessStatusCode, await resent.Content.ReadAsStringAsync());
            Assert.NotEqual(s.ManagerName, Line(await resent.Content.ReadFromJsonAsync<JsonElement>(), s.Cabbage).GetProperty("countedBy").GetString());

            // 沒有人真的改過數量，不會被標成要老闆：差異 0.06%，店長可以確認
            await SubmitAsync(s.Staff, count);
            Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(s.Manager, count, await GetAsync(s.Manager, count))).StatusCode);
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 前端送回只到毫秒的時間_仍然認得出沒改過()
    {
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 4900m));   // 伺服器記下的時間到 100 奈秒
        var at = Line(await GetAsync(s.Manager, count), s.Cabbage).GetProperty("countedAt").GetDateTimeOffset();
        var millis = at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fff'Z'");   // JavaScript 的 Date 只保留到毫秒

        var resent = await s.Manager.PutAsync($"/api/inventory-counts/{count}/lines", new StringContent(
            $$"""{ "lines": [ { "ingredientId": {{s.Cabbage}}, "countedQty": 4900, "countedAt": "{{millis}}" } ] }""",
            System.Text.Encoding.UTF8, "application/json"));

        Assert.True(resent.IsSuccessStatusCode, await resent.Content.ReadAsStringAsync());
        Assert.NotEqual(s.ManagerName, Line(await resent.Content.ReadFromJsonAsync<JsonElement>(), s.Cabbage).GetProperty("countedBy").GetString());
    }

    [Fact]
    public async Task 拿舊畫面退回或取消_帶上版本號回409()
    {
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        await CountAsync(s.Staff, count, (s.Cabbage, 4000m), (s.Pork, 2000m));
        await SubmitAsync(s.Staff, count);
        var stale = (await GetAsync(s.Manager, count)).GetProperty("rowVersion").GetString();

        // 別的店長先退回、員工重盤後再送出
        Assert.Equal(HttpStatusCode.OK, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/return",
            new { reason = "高麗菜再數一次", recountIngredientIds = new[] { s.Cabbage } })).StatusCode);
        await CountAsync(s.Staff, count, (s.Cabbage, 4800m));
        await SubmitAsync(s.Staff, count);

        Assert.Equal(HttpStatusCode.Conflict, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/return",
            new { reason = "舊畫面", recountIngredientIds = new[] { s.Cabbage }, rowVersion = stale })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/cancel",
            new { reason = "舊畫面", rowVersion = stale })).StatusCode);
        Assert.Equal(4800m, Line(await GetAsync(s.Manager, count), s.Cabbage).GetProperty("countedQty").GetDecimal());   // 重盤的數字還在
    }

    [Fact]
    public async Task 退回過的取消盤點單_清空的品項也是紀錄_食材不能刪除()
    {
        // 退回時要重盤的品項被清空，看不出曾經數過；退回過的單一律保留
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        var beef = await CreateIngredientAsync(boss, s.StoreId, "牛肉", 5000m, 0m);
        var count = await StartAsync(s.Manager, ingredientIds: [beef]);
        await CountAsync(s.Staff, count, (beef, 1000m));
        await SubmitAsync(s.Staff, count);
        Assert.Equal(HttpStatusCode.OK, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/return", new { reason = "再數一次" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await boss.PostAsJsonAsync($"/api/inventory-counts/{count}/cancel", new { reason = "取消" })).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict, (await boss.DeleteAsync($"/api/ingredients/{beef}")).StatusCode);
    }

    [Fact]
    public async Task 有門檻時先全部退回再取消_一樣要老闆_退回原因不會被取消蓋掉()
    {
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("/api/settings", new { countVarianceApprovalPercent = 2.0m })).StatusCode);
            var count = await StartAsync(s.Manager);
            await CountAsync(s.Staff, count, (s.Cabbage, 4990m), (s.Pork, 2000m));   // 差異 0.06%
            await SubmitAsync(s.Staff, count);
            Assert.Equal(HttpStatusCode.OK, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/return", new { reason = "全部重數" })).StatusCode);

            Assert.Equal(HttpStatusCode.Forbidden, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/cancel", new { reason = "清空後取消" })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await boss.PostAsJsonAsync($"/api/inventory-counts/{count}/cancel", new { reason = "老闆取消" })).StatusCode);
            var saved = await GetAsync(boss, count);
            Assert.Equal(("老闆取消", "全部重數"), (saved.GetProperty("returnOrCancelReason").GetString(), saved.GetProperty("returnReason").GetString()));
        }
        finally
        {
            await RestoreDefaultsAsync(boss);
        }
    }

    [Fact]
    public async Task 盤點中拿舊畫面取消_員工剛輸入過數量_回409()
    {
        var s = await SetUpAsync();
        var count = await StartAsync(s.Manager);
        var stale = (await GetAsync(s.Manager, count)).GetProperty("rowVersion").GetString();
        await CountAsync(s.Staff, count, (s.Cabbage, 4990m));

        Assert.Equal(HttpStatusCode.Conflict, (await s.Manager.PostAsJsonAsync($"/api/inventory-counts/{count}/cancel",
            new { reason = "舊畫面", rowVersion = stale })).StatusCode);
    }

    [Fact]
    public async Task 刪除食材也先鎖食材再刪異動紀錄()
    {
        // 盤點取快照時鎖住食材再讀紀錄；刪除若先刪紀錄，盤點會讀不到期初庫存的紀錄（刪除之後又可能因外鍵回滾）
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        var onion = await CreateIngredientAsync(boss, s.StoreId, "洋蔥", 100m, 0m);   // 建立時留下期初庫存的紀錄

        await using var locker = db.CreateContext();
        await using var held = await locker.Database.BeginTransactionAsync();
        await locker.Database.ExecuteSqlAsync($"SELECT Id FROM Ingredients WITH (UPDLOCK, ROWLOCK, INDEX(PK_Ingredients)) WHERE Id = {onion}");
        var before = await LogCountNoLockAsync(onion);
        var delete = boss.DeleteAsync($"/api/ingredients/{onion}");
        await Task.Delay(1500);
        var whileBlocked = await LogCountNoLockAsync(onion);
        await held.CommitAsync();

        Assert.Equal(HttpStatusCode.NoContent, (await delete).StatusCode);
        Assert.Equal(before, whileBlocked);   // 被擋住時還沒刪紀錄
    }

    // ---------- 測試輔助 ----------

    private record Setup(int StoreId, string ManagerName, HttpClient Manager, HttpClient Staff, int Cabbage, int Pork, int Product);

    private async Task<Setup> SetUpAsync()
    {
        var (storeId, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var staffName = await TestStores.CreateStaffAsync(db, storeId);
        var boss = await api.CreateClientAsAsync("boss");
        var manager = await api.CreateClientAsAsync(managerName);
        var staff = await api.CreateClientAsAsync(staffName);
        var cabbage = await CreateIngredientAsync(boss, storeId, "高麗菜", 5000m, 0.05m);
        var pork = await CreateIngredientAsync(boss, storeId, "豬肉", 2000m, 0.3m);
        var product = await manager.PostAsJsonAsync("/api/products", new
        {
            name = $"炒高麗菜-{Guid.NewGuid():N}"[..20], price = 100m,
            recipe = new[] { new { ingredientId = cabbage, quantity = 300m }, new { ingredientId = pork, quantity = 100m } },
        });
        Assert.Equal(HttpStatusCode.Created, product.StatusCode);
        var productId = (await product.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        return new Setup(storeId, managerName, manager, staff, cabbage, pork, productId);
    }

    private static async Task<int> CreateIngredientAsync(HttpClient boss, int storeId, string name, decimal stock, decimal unitCost)
    {
        var response = await boss.PostAsJsonAsync("/api/ingredients",
            new { name = $"{name}-{Guid.NewGuid():N}"[..20], unit = "g", stock, safetyStock = 0, unitCost, storeId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    private static async Task<int> StartAsync(HttpClient manager, int[]? ingredientIds = null)
    {
        var response = await manager.PostAsJsonAsync("/api/inventory-counts", new { ingredientIds });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, int count) =>
        await client.GetFromJsonAsync<JsonElement>($"/api/inventory-counts/{count}");

    private static JsonElement Line(JsonElement count, int ingredientId) =>
        count.GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("ingredientId").GetInt32() == ingredientId);

    private static async Task CountAsync(HttpClient client, int count, params (int IngredientId, decimal Qty)[] lines)
    {
        var response = await client.PutAsJsonAsync($"/api/inventory-counts/{count}/lines",
            new { lines = lines.Select(l => new { ingredientId = l.IngredientId, countedQty = l.Qty }) });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task SubmitAsync(HttpClient client, int count)
    {
        var response = await client.PostAsJsonAsync($"/api/inventory-counts/{count}/submit", new { });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, int count, JsonElement reviewed) =>
        client.PostAsJsonAsync($"/api/inventory-counts/{count}/confirm", new { rowVersion = reviewed.GetProperty("rowVersion").GetString() });

    private static async Task ServeAsync(Setup s)
    {
        var response = await s.Staff.PostAsJsonAsync($"/api/products/{s.Product}/serve", new { quantity = 1 });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<decimal> StockAsync(HttpClient client, int ingredientId) =>
        (await client.GetFromJsonAsync<JsonElement>($"/api/ingredients/{ingredientId}")).GetProperty("stock").GetDecimal();

    private static async Task<JsonElement> IngredientAsync(HttpClient client, int ingredientId) =>
        await client.GetFromJsonAsync<JsonElement>($"/api/ingredients/{ingredientId}");

    /// <summary>老闆修改食材（食材是老闆建立的，單價也一起送回原值）</summary>
    private static async Task<HttpResponseMessage> UpdateIngredientAsync(HttpClient boss, int ingredientId, decimal stock, decimal safetyStock)
    {
        var current = await IngredientAsync(boss, ingredientId);
        return await boss.PutAsJsonAsync($"/api/ingredients/{ingredientId}", new
        {
            name = current.GetProperty("name").GetString(), unit = current.GetProperty("unit").GetString(),
            stock, safetyStock, unitCost = current.GetProperty("unitCost").GetDecimal(),
            rowVersion = current.GetProperty("rowVersion").GetString(),
        });
    }

    private static async Task SetStockLevelsAsync(HttpClient boss, int ingredientId, decimal safetyStock, decimal maxStockQty)
    {
        var current = await IngredientAsync(boss, ingredientId);
        var response = await boss.PutAsJsonAsync($"/api/ingredients/{ingredientId}", new
        {
            name = current.GetProperty("name").GetString(), unit = current.GetProperty("unit").GetString(),
            stock = current.GetProperty("stock").GetDecimal(), safetyStock, maxStockQty,
            unitCost = current.GetProperty("unitCost").GetDecimal(), rowVersion = current.GetProperty("rowVersion").GetString(),
        });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>店長在自己門市建立食材（沒有單價：不是總部管理的食材，店長可以修改）</summary>
    private static async Task<int> CreateStoreIngredientAsync(HttpClient manager, string name, decimal stock)
    {
        var response = await manager.PostAsJsonAsync("/api/ingredients",
            new { name = $"{name}-{Guid.NewGuid():N}"[..20], unit = "g", stock, safetyStock = 0 });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    private static async Task<HttpResponseMessage> UpdateAsManagerAsync(HttpClient manager, int ingredientId, decimal stock, decimal safetyStock)
    {
        var current = await IngredientAsync(manager, ingredientId);
        return await manager.PutAsJsonAsync($"/api/ingredients/{ingredientId}", new
        {
            name = current.GetProperty("name").GetString(), unit = current.GetProperty("unit").GetString(),
            stock, safetyStock, rowVersion = current.GetProperty("rowVersion").GetString(),
        });
    }

    /// <summary>已送出的單不能再送出（順便確認送出的狀態改變已經保存）</summary>
    private static async Task SubmitAgainIsRejectedAsync(Setup s, int count) =>
        Assert.Equal(HttpStatusCode.Conflict, (await s.Staff.PostAsJsonAsync($"/api/inventory-counts/{count}/submit", new { })).StatusCode);

    /// <summary>連還沒提交的也算（NOLOCK）：用來看被擋住的操作有沒有先寫了紀錄</summary>
    private async Task<int> LogCountNoLockAsync(int ingredientId)
    {
        await using var ctx = db.CreateContext();
        return await ctx.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM StockLogs WITH (NOLOCK) WHERE IngredientId = {ingredientId}").SingleAsync();
    }

    private static async Task RestoreDefaultsAsync(HttpClient boss)
    {
        Assert.Equal(HttpStatusCode.OK, (await boss.PostAsJsonAsync("/api/settings/preset", new { scale = "SingleStore", businessType = "FullService" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await boss.PutAsJsonAsync("/api/settings", new { reportingPeriod = "CalendarMonth" })).StatusCode);
    }
}
