using System.Net;
using System.Net.Http.Json;
using InventoryApi.Models;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Tests;

/// <summary>
/// 收貨入庫與短收結案的整合測試（PR 2-4），透過真實 HTTP 請求驗證。
///
/// 規則摘要（設計文件 3.3）：
/// - 已核准、部分到貨的單可以收貨，可以分好幾次；每次產生一張收貨單
/// - 每一項分成實收（入庫）與拒收（不入庫、要填原因）；拒收的量不算已收
/// - 累計實收不可超過 叫貨數量 ×（1 ＋ 超收容差%），容差在送出叫貨單時固定；超過回 422
/// - 收貨要帶叫貨單的版本號：連按兩次或兩人同時收貨，只會入庫一次
/// - 員工、店長可以收貨；老闆在「老闆可以建單」開啟時也可以（小餐廳）；建單者自己收貨時標記起來
/// - 供應商確定不再送：店長或老闆結案（要填原因），未到的量不再算在途
///
/// 每個測試都在自己的測試門市進行（TestStores）。食材單價每公克 1 元。
/// </summary>
[Collection(DatabaseCollection.Name)]
public class GoodsReceiptTests(DatabaseFixture db, ApiFactory api)
{
    // ==================== 收貨 ====================

    [Fact]
    public async Task 分兩次收齊_狀態依序變成部分到貨與已到齊_庫存增加並寫入進貨紀錄()
    {
        var s = await SetUpAsync();
        var order = await CreateApprovedOrderAsync(s, (s.CabbageId, 1000), (s.PorkId, 500));

        var first = await ReceiveAsync(s.Manager, order.Id, order.RowVersion, (s.CabbageId, 600, 0, null));
        var second = await ReceiveAsync(s.Manager, order.Id, first.PurchaseOrderRowVersion,
            (s.CabbageId, 400, 0, null), (s.PorkId, 500, 0, null));

        Assert.Equal("PartiallyReceived", first.PurchaseOrderStatus);
        Assert.Equal("Received", second.PurchaseOrderStatus);
        Assert.Equal((1000m, 500m), (await StockAsync(s.CabbageId), await StockAsync(s.PorkId)));

        // 每一筆入庫都有進貨的異動紀錄，並連到收貨單（追查「這筆庫存是哪一次到貨的」）
        await using var ctx = db.CreateContext();
        var logs = await ctx.StockLogs.Where(l => l.IngredientId == s.CabbageId).OrderBy(l => l.Id).ToListAsync();
        Assert.Equal([600m, 400m], logs.Select(l => l.Change));
        Assert.All(logs, l => Assert.Equal(StockLogType.Receive, l.Type));
        Assert.Equal([first.Id, second.Id], logs.Select(l => l.GoodsReceiptId!.Value));
    }

    [Fact]
    public async Task 拒收的數量不入庫也不算已收_要填原因()
    {
        var s = await SetUpAsync();
        var order = await CreateApprovedOrderAsync(s, (s.CabbageId, 1000));

        var withoutReason = await PostReceiptAsync(s.Manager, order.Id, order.RowVersion, (s.CabbageId, 600, 400, null));
        var receipt = await ReceiveAsync(s.Manager, order.Id, order.RowVersion, (s.CabbageId, 600, 400, "菜葉爛掉"));

        Assert.Equal(HttpStatusCode.BadRequest, withoutReason.StatusCode);
        Assert.Equal("PartiallyReceived", receipt.PurchaseOrderStatus);   // 拒收的 400 還沒到，供應商可以補送
        Assert.Equal(600m, await StockAsync(s.CabbageId));
        var line = Assert.Single(receipt.Lines);
        Assert.Equal((600m, 400m, "菜葉爛掉"), (line.AcceptedQty, line.RejectedQty, line.RejectReason));
        Assert.Equal(600m, (await GetOrderAsync(s.Manager, order.Id)).Lines.Single().ReceivedQty);
    }

    [Fact]
    public async Task 超過容差回422_列出超收品項_庫存與已收數量不變()
    {
        var s = await SetUpAsync(tolerancePercent: 5);
        var order = await CreateApprovedOrderAsync(s, (s.CabbageId, 1000));

        var over = await PostReceiptAsync(s.Manager, order.Id, order.RowVersion, (s.CabbageId, 1051, 0, null));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, over.StatusCode);
        Assert.Contains("1050", await over.Content.ReadAsStringAsync());   // 告訴現場最多可以收多少
        Assert.Equal(0m, await StockAsync(s.CabbageId));
        Assert.Equal(0m, (await GetOrderAsync(s.Manager, order.Id)).Lines.Single().ReceivedQty);
    }

    [Fact]
    public async Task 容差在送出時固定在叫貨單上_之後改規則不影響已送出的單()
    {
        var s = await SetUpAsync(tolerancePercent: 5);
        var order = await CreateApprovedOrderAsync(s, (s.CabbageId, 1000));
        Assert.Equal(5m, order.OverReceiptTolerancePercent);

        // 老闆之後把容差改成 0%：已經送出的單仍依送出時的 5%（業界做法：Oracle 的容差在建單時帶到單上）
        var boss = await api.CreateClientAsAsync("boss");
        var policy = (await boss.GetFromJsonAsync<List<PolicyDto>>("/api/approval-policies"))!.Single(p => p.StoreId == s.StoreId);
        var update = await boss.PutAsJsonAsync($"/api/approval-policies/{policy.Id}", new
        {
            maxOrderAmount = policy.MaxOrderAmount, overReceiptTolerancePercent = 0m, rowVersion = policy.RowVersion,
        });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);

        var receipt = await ReceiveAsync(s.Manager, order.Id, order.RowVersion, (s.CabbageId, 1050, 0, null));

        Assert.Equal("Received", receipt.PurchaseOrderStatus);
        Assert.Equal(1050m, await StockAsync(s.CabbageId));
    }

    [Fact]
    public async Task 待核准的單不能收貨_結案後也不能收貨()
    {
        var s = await SetUpAsync();
        var pending = await CreateOrderAsync(s.Manager, (s.CabbageId, 1000));   // 門市沒有規則：需要老闆核准，維持待核准
        var closed = await CreateApprovedOrderAsync(s, (s.CabbageId, 1000));
        await ReceiveAsync(s.Manager, closed.Id, closed.RowVersion, (s.CabbageId, 100, 0, null));
        var closeResponse = await s.Manager.PostAsJsonAsync($"/api/purchase-orders/{closed.Id}/close", new { reason = "供應商停產" });
        Assert.Equal(HttpStatusCode.OK, closeResponse.StatusCode);
        var closedOrder = await closeResponse.Content.ReadFromJsonAsync<OrderDto>();

        var receivePending = await PostReceiptAsync(s.Manager, pending.Id, pending.RowVersion, (s.CabbageId, 100, 0, null));
        var receiveClosed = await PostReceiptAsync(s.Manager, closed.Id, closedOrder!.RowVersion, (s.CabbageId, 100, 0, null));

        Assert.Equal(HttpStatusCode.Conflict, receivePending.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, receiveClosed.StatusCode);
        Assert.Equal(100m, await StockAsync(s.CabbageId));

    }

    [Fact]
    public async Task 收貨要帶最新的版本號_用舊版本再送一次回409_庫存只加一次()
    {
        var s = await SetUpAsync();
        var order = await CreateApprovedOrderAsync(s, (s.CabbageId, 1000));

        // 例如網路慢，現場人員連按兩次「確認收貨」
        await ReceiveAsync(s.Manager, order.Id, order.RowVersion, (s.CabbageId, 300, 0, null));
        var again = await PostReceiptAsync(s.Manager, order.Id, order.RowVersion, (s.CabbageId, 300, 0, null));

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(300m, await StockAsync(s.CabbageId));
    }

    [Fact]
    public async Task 同時送出兩次收貨_只入庫一次()
    {
        // 兩個請求真的同時送出（例如兩位員工同時按下確認），重複 5 輪。
        // 刻意用「已經部分到貨、這次也只收一部分」的情況：狀態維持「部分到貨」不會改變，
        // 只有品項的已收數量變動（品項沒有版本號），最容易兩邊都寫入成功、入庫兩次
        for (var round = 0; round < 5; round++)
        {
            var s = await SetUpAsync();
            var order = await CreateApprovedOrderAsync(s, (s.CabbageId, 1000));
            var first = await ReceiveAsync(s.Manager, order.Id, order.RowVersion, (s.CabbageId, 100, 0, null));
            var staff = await api.CreateClientAsAsync(await TestStores.CreateStaffAsync(db, s.StoreId));

            var results = await Task.WhenAll(
                PostReceiptAsync(s.Manager, order.Id, first.PurchaseOrderRowVersion, (s.CabbageId, 300, 0, null)),
                PostReceiptAsync(staff, order.Id, first.PurchaseOrderRowVersion, (s.CabbageId, 300, 0, null)));

            Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], results.Select(r => r.StatusCode).Order());
            Assert.Equal(400m, await StockAsync(s.CabbageId));
            Assert.Equal(400m, (await GetOrderAsync(s.Manager, order.Id)).Lines.Single().ReceivedQty);
        }
    }

    [Fact]
    public async Task 員工可以收貨_下單者自己收貨時標記起來_修改過單據的人也算下單者()
    {
        var s = await SetUpAsync();
        var staff = await api.CreateClientAsAsync(await TestStores.CreateStaffAsync(db, s.StoreId));
        var order = await CreateApprovedOrderAsync(s, (s.CabbageId, 1000));

        var byStaff = await ReceiveAsync(staff, order.Id, order.RowVersion, (s.CabbageId, 400, 0, null));
        var byCreator = await ReceiveAsync(s.Manager, order.Id, byStaff.PurchaseOrderRowVersion, (s.CabbageId, 600, 0, null));

        // 下單和收貨盡量由不同人負責；小店人手不足時允許，但標記起來供事後稽核
        Assert.False(byStaff.ReceivedByOrderer);
        Assert.True(byCreator.ReceivedByOrderer);

        // 另一張單：店長建立、老闆修改後直接核准（老闆是最後送出內容的人），老闆自己收貨也要標記
        var boss = await api.CreateClientAsAsync("boss");
        var other = await CreateOrderAsync(s.Manager, (s.CabbageId, 1000));
        var revised = await (await boss.PutAsJsonAsync($"/api/purchase-orders/{other.Id}", new
        {
            lines = new[] { new { ingredientId = s.CabbageId, quantity = 800m } }, rowVersion = other.RowVersion,
        })).Content.ReadFromJsonAsync<OrderDto>();
        var byReviser = await ReceiveAsync(boss, other.Id, revised!.RowVersion, (s.CabbageId, 800, 0, null));
        Assert.True(byReviser.ReceivedByOrderer);
    }

    [Fact]
    public async Task 老闆在系統設定開啟時可以收貨_關閉時回403()
    {
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");
        var order = await CreateApprovedOrderAsync(s, (s.CabbageId, 1000));
        try
        {
            // 小餐廳：老闆自己叫貨，也自己收貨
            var allowed = await ReceiveAsync(boss, order.Id, order.RowVersion, (s.CabbageId, 400, 0, null));

            // 大型連鎖：總部不參與日常採購，收貨由門市處理
            await boss.PutAsJsonAsync("/api/settings", new { ownerCanCreatePurchaseOrders = false });
            var blocked = await PostReceiptAsync(boss, order.Id, allowed.PurchaseOrderRowVersion, (s.CabbageId, 100, 0, null));

            Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        }
        finally
        {
            // 系統設定是全系統共用的：一定要改回預設，避免影響其他測試
            await boss.PutAsJsonAsync("/api/settings", new { ownerCanCreatePurchaseOrders = true });
        }
    }

    [Fact]
    public async Task 收貨內容不合理時回400()
    {
        var s = await SetUpAsync();
        var order = await CreateApprovedOrderAsync(s, (s.CabbageId, 1000));

        var notInOrder = await PostReceiptAsync(s.Manager, order.Id, order.RowVersion, (s.PorkId, 100, 0, null));
        var duplicated = await PostReceiptAsync(s.Manager, order.Id, order.RowVersion, (s.CabbageId, 100, 0, null), (s.CabbageId, 100, 0, null));
        var nothing = await PostReceiptAsync(s.Manager, order.Id, order.RowVersion, (s.CabbageId, 0, 0, null));
        var negative = await PostReceiptAsync(s.Manager, order.Id, order.RowVersion, (s.CabbageId, -1, 0, null));
        var noLines = await PostReceiptAsync(s.Manager, order.Id, order.RowVersion);
        // 沒有拒收卻填了原因：原因會被丟掉，要讓使用者知道（例如其實想拒收卻忘了填數量）
        var reasonWithoutRejection = await PostReceiptAsync(s.Manager, order.Id, order.RowVersion, (s.CabbageId, 100, 0, "包裝破損"));

        Assert.All(new[] { notInOrder, duplicated, nothing, negative, noLines, reasonWithoutRejection },
            r => Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode));
        Assert.Equal(0m, await StockAsync(s.CabbageId));
    }

    [Fact]
    public async Task 不能收他店的單()
    {
        var s = await SetUpAsync();
        var (_, otherManager) = await TestStores.CreateStoreWithManagerAsync(db);
        var order = await CreateApprovedOrderAsync(s, (s.CabbageId, 1000));
        var other = await api.CreateClientAsAsync(otherManager);

        var response = await PostReceiptAsync(other, order.Id, order.RowVersion, (s.CabbageId, 100, 0, null));
        var list = await other.GetAsync($"/api/purchase-orders/{order.Id}/receipts");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, list.StatusCode);
    }

    [Fact]
    public async Task 查看收貨紀錄_員工也看得到()
    {
        var s = await SetUpAsync();
        var staff = await api.CreateClientAsAsync(await TestStores.CreateStaffAsync(db, s.StoreId));
        var order = await CreateApprovedOrderAsync(s, (s.CabbageId, 1000));
        var first = await ReceiveAsync(s.Manager, order.Id, order.RowVersion, (s.CabbageId, 400, 0, null));
        await ReceiveAsync(staff, order.Id, first.PurchaseOrderRowVersion, "司機遲到", (s.CabbageId, 500, 100, "壓傷"));

        var receipts = await staff.GetFromJsonAsync<List<ReceiptDto>>($"/api/purchase-orders/{order.Id}/receipts");

        Assert.Equal(2, receipts!.Count);
        Assert.Equal("司機遲到", receipts[1].Note);
        Assert.Equal((500m, 100m), (receipts[1].Lines.Single().AcceptedQty, receipts[1].Lines.Single().RejectedQty));
    }

    [Fact]
    public async Task 收貨後_未到貨數量與建議叫貨量跟著更新()
    {
        var s = await SetUpAsync();
        var maxStock = await s.Manager.PutAsJsonAsync($"/api/ingredients/{s.CabbageId}", new
        {
            name = s.CabbageName, unit = "g", stock = 0m, safetyStock = 0m, maxStockQty = 5000m,
            rowVersion = (await GetIngredientAsync(s.Manager, s.CabbageId)).RowVersion,
        });
        Assert.Equal(HttpStatusCode.OK, maxStock.StatusCode);
        var order = await CreateApprovedOrderAsync(s, (s.CabbageId, 1000));

        await ReceiveAsync(s.Manager, order.Id, order.RowVersion, (s.CabbageId, 600, 0, null));

        var ingredient = await GetIngredientAsync(s.Manager, s.CabbageId);
        Assert.Equal((600m, 400m), (ingredient.Stock, ingredient.InTransitQty));
        Assert.Equal(4000m, ingredient.SuggestedOrderQty);   // 5000 − 600 − 400
    }

    // ==================== 短收結案 ====================

    [Fact]
    public async Task 部分到貨後結案_狀態短收結案_未到的不再算在途()
    {
        var s = await SetUpAsync();
        var order = await CreateApprovedOrderAsync(s, (s.CabbageId, 1000));
        await ReceiveAsync(s.Manager, order.Id, order.RowVersion, (s.CabbageId, 600, 0, null));

        var response = await s.Manager.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/close", new { reason = "供應商缺貨，剩下的不補" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var closed = await response.Content.ReadFromJsonAsync<OrderDto>();
        Assert.Equal(("Closed", "供應商缺貨，剩下的不補"), (closed!.Status, closed.CloseReason));
        Assert.Equal(s.ManagerName, closed.Closed!.Username);
        Assert.Equal(0m, (await GetIngredientAsync(s.Manager, s.CabbageId)).InTransitQty);   // 400 不會再來
    }

    [Fact]
    public async Task 已核准但還沒有任何收貨紀錄的單不能結案_要改用取消()
    {
        var s = await SetUpAsync();
        var order = await CreateApprovedOrderAsync(s, (s.CabbageId, 1000));

        // 一項都沒收過：「短收結案」和「取消」在報表上會分不清楚，這種情況應該取消
        var close = await s.Manager.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/close", new { reason = "供應商整批送不了" });

        Assert.Equal(HttpStatusCode.Conflict, close.StatusCode);
        Assert.Contains("取消", await close.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task 結案後_沒有送來的金額不再算進店長的本週累計()
    {
        await WeekBoundary.AvoidAsync();   // 用到本週累計：避開台灣時間週一 00:00 的週界
        var s = await SetUpAsync(tolerancePercent: 0, maxWeeklyAmount: 1500);
        var order = await CreateOrderAsync(s.Manager, (s.CabbageId, 1000));   // 1,000 元，店長可以自己核准
        var approved = await (await s.Manager.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/approve",
            new { rowVersion = order.RowVersion })).Content.ReadFromJsonAsync<OrderDto>();
        await ReceiveAsync(s.Manager, order.Id, approved!.RowVersion, (s.CabbageId, 200, 0, null));
        var close = await s.Manager.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/close", new { reason = "只送來 200" });
        Assert.Equal(HttpStatusCode.OK, close.StatusCode);

        // 實際採購只有 200 元：再叫 1,000 元，本週累計 1,200 元，仍在每週上限 1,500 元內
        var next = await CreateOrderAsync(s.Manager, (s.CabbageId, 1000));

        Assert.Equal("Manager", next.ApprovalLevel);
    }

    [Fact]
    public async Task 結案的單計入本週累計時_超收的部分不會讓累計變高()
    {
        await WeekBoundary.AvoidAsync();
        var s = await SetUpAsync(tolerancePercent: 10, maxWeeklyAmount: 300);
        var order = await CreateOrderAsync(s.Manager, (s.CabbageId, 100), (s.PorkId, 100));   // 200 元
        var approved = await (await s.Manager.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/approve",
            new { rowVersion = order.RowVersion })).Content.ReadFromJsonAsync<OrderDto>();
        await ReceiveAsync(s.Manager, order.Id, approved!.RowVersion, (s.CabbageId, 110, 0, null));   // 高麗菜容差內超收
        await s.Manager.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/close", new { reason = "豬肉不送了" });

        // 結案的單算實收、但每項最多算到叫貨量：100 元（不是 110 元）。再叫 200 元，累計 300 元，剛好在上限內
        var next = await CreateOrderAsync(s.Manager, (s.CabbageId, 200));

        Assert.Equal("Manager", next.ApprovalLevel);
    }

    [Fact]
    public async Task 結案要填原因_員工不能結案_待核准的單不能結案()
    {
        var s = await SetUpAsync();
        var staff = await api.CreateClientAsAsync(await TestStores.CreateStaffAsync(db, s.StoreId));
        var approved = await CreateApprovedOrderAsync(s, (s.CabbageId, 1000));
        var pending = await CreateOrderAsync(s.Manager, (s.CabbageId, 1000));

        var noReason = await s.Manager.PostAsJsonAsync($"/api/purchase-orders/{approved.Id}/close", new { reason = " " });
        var byStaff = await staff.PostAsJsonAsync($"/api/purchase-orders/{approved.Id}/close", new { reason = "缺貨" });
        var closePending = await s.Manager.PostAsJsonAsync($"/api/purchase-orders/{pending.Id}/close", new { reason = "缺貨" });

        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, byStaff.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, closePending.StatusCode);   // 還沒送給供應商的單應該取消
    }

    [Fact]
    public async Task 整批拒收後_單據仍是已核准_但已有收貨紀錄_不能修改或取消_只能結案()
    {
        var s = await SetUpAsync();
        var order = await CreateApprovedOrderAsync(s, (s.CabbageId, 1000));
        var receipt = await ReceiveAsync(s.Manager, order.Id, order.RowVersion, (s.CabbageId, 0, 1000, "整批發霉"));
        Assert.Equal("Approved", receipt.PurchaseOrderStatus);   // 什麼都沒入庫，供應商可以重送

        // 收貨紀錄指向這張單的品項：修改品項或取消，稽核時就對不起來
        var update = await s.Manager.PutAsJsonAsync($"/api/purchase-orders/{order.Id}", new
        {
            lines = new[] { new { ingredientId = s.PorkId, quantity = 100m } }, rowVersion = receipt.PurchaseOrderRowVersion,
        });
        var cancel = await s.Manager.PostAsync($"/api/purchase-orders/{order.Id}/cancel", null);
        var close = await s.Manager.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/close", new { reason = "供應商不重送" });

        Assert.Equal(HttpStatusCode.Conflict, update.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, cancel.StatusCode);
        Assert.Equal(HttpStatusCode.OK, close.StatusCode);
    }

    [Fact]
    public async Task 數量超過系統可記錄的上限時回422_而不是500()
    {
        // 容差 100% 時，累計實收最多是叫貨量的 2 倍，可能超過欄位上限 99,999,999.99
        var s = await SetUpAsync(tolerancePercent: 100);
        var order = await CreateApprovedOrderAsync(s, (s.CabbageId, 60_000_000));
        var first = await ReceiveAsync(s.Manager, order.Id, order.RowVersion, (s.CabbageId, 50_000_000, 0, null));

        var second = await PostReceiptAsync(s.Manager, order.Id, first.PurchaseOrderRowVersion, (s.CabbageId, 50_000_000, 0, null));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, second.StatusCode);
        Assert.Equal(50_000_000m, await StockAsync(s.CabbageId));
    }

    [Fact]
    public async Task 已經收過貨的單不能取消_只能結案()
    {
        var s = await SetUpAsync();
        var order = await CreateApprovedOrderAsync(s, (s.CabbageId, 1000));
        await ReceiveAsync(s.Manager, order.Id, order.RowVersion, (s.CabbageId, 600, 0, null));

        // 庫存已經加上去了，取消會造成帳實不符
        var cancel = await s.Manager.PostAsync($"/api/purchase-orders/{order.Id}/cancel", null);

        Assert.Equal(HttpStatusCode.Conflict, cancel.StatusCode);
    }

    // ---------- 測試輔助 ----------

    private record StampDto(int UserId, string Username, DateTime At);
    private record OrderLineDto(int IngredientId, decimal OrderedQty, decimal ReceivedQty);
    private record OrderDto(int Id, string Status, string ApprovalLevel, decimal OverReceiptTolerancePercent, List<OrderLineDto> Lines,
        StampDto? Closed, string? CloseReason, string RowVersion);
    private record ReceiptLineDto(int IngredientId, decimal AcceptedQty, decimal RejectedQty, string? RejectReason);
    private record ReceiptDto(int Id, int PurchaseOrderId, string? Note, bool ReceivedByOrderer, List<ReceiptLineDto> Lines,
        string PurchaseOrderStatus, string PurchaseOrderRowVersion);
    private record PolicyDto(int Id, int StoreId, decimal MaxOrderAmount, string RowVersion);
    private record IngredientDto(int Id, decimal Stock, decimal InTransitQty, decimal? SuggestedOrderQty, string RowVersion);
    private record IdDto(int Id);

    private record Setup(int StoreId, string ManagerName, HttpClient Manager, int CabbageId, string CabbageName, int PorkId);

    /// <summary>
    /// 建立測試門市、店長、兩個食材（庫存 0、單價每公克 1 元）。
    /// 有指定容差時，另外建立平常規則（單張上限 100 萬元：店長可以自己核准）
    /// </summary>
    private async Task<Setup> SetUpAsync(decimal? tolerancePercent = null, decimal? maxWeeklyAmount = null)
    {
        var (storeId, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var boss = await api.CreateClientAsAsync("boss");
        var cabbageName = $"高麗菜-{Guid.NewGuid():N}"[..20];
        var cabbage = await CreateIngredientAsync(boss, storeId, cabbageName);
        var pork = await CreateIngredientAsync(boss, storeId, $"豬肉-{Guid.NewGuid():N}"[..20]);
        if (tolerancePercent is decimal tolerance)
        {
            var policy = await boss.PostAsJsonAsync("/api/approval-policies",
                new { storeIds = new[] { storeId }, maxOrderAmount = maxWeeklyAmount ?? 1_000_000m, maxWeeklyAmount,
                      overReceiptTolerancePercent = tolerance });
            Assert.Equal(HttpStatusCode.Created, policy.StatusCode);
        }
        return new Setup(storeId, managerName, await api.CreateClientAsAsync(managerName), cabbage, cabbageName, pork);
    }

    private static async Task<int> CreateIngredientAsync(HttpClient boss, int storeId, string name)
    {
        var response = await boss.PostAsJsonAsync("/api/ingredients",
            new { name, unit = "g", stock = 0m, safetyStock = 0m, unitCost = 1m, storeId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<IdDto>())!.Id;
    }

    private static async Task<OrderDto> CreateOrderAsync(HttpClient client, params (int IngredientId, decimal Quantity)[] lines)
    {
        var response = await client.PostAsJsonAsync("/api/purchase-orders",
            new { lines = lines.Select(l => new { ingredientId = l.IngredientId, quantity = l.Quantity }) });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OrderDto>())!;
    }

    /// <summary>店長建單後由老闆核准（不論門市有沒有規則都能核准）</summary>
    private async Task<OrderDto> CreateApprovedOrderAsync(Setup s, params (int IngredientId, decimal Quantity)[] lines)
    {
        var order = await CreateOrderAsync(s.Manager, lines);
        var boss = await api.CreateClientAsAsync("boss");
        var response = await boss.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/approve", new { rowVersion = order.RowVersion });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OrderDto>())!;
    }

    private static Task<HttpResponseMessage> PostReceiptAsync(HttpClient client, int orderId, string rowVersion,
        params (int IngredientId, decimal Accepted, decimal Rejected, string? Reason)[] lines) =>
        PostReceiptAsync(client, orderId, rowVersion, note: null, lines);

    private static Task<HttpResponseMessage> PostReceiptAsync(HttpClient client, int orderId, string rowVersion, string? note,
        params (int IngredientId, decimal Accepted, decimal Rejected, string? Reason)[] lines) =>
        client.PostAsJsonAsync($"/api/purchase-orders/{orderId}/receipts", new
        {
            rowVersion, note,
            lines = lines.Select(l => new { ingredientId = l.IngredientId, acceptedQty = l.Accepted, rejectedQty = l.Rejected, rejectReason = l.Reason }),
        });

    private static async Task<ReceiptDto> ReceiveAsync(HttpClient client, int orderId, string rowVersion,
        params (int IngredientId, decimal Accepted, decimal Rejected, string? Reason)[] lines) =>
        await ReceiveAsync(client, orderId, rowVersion, note: null, lines);

    private static async Task<ReceiptDto> ReceiveAsync(HttpClient client, int orderId, string rowVersion, string? note,
        params (int IngredientId, decimal Accepted, decimal Rejected, string? Reason)[] lines)
    {
        var response = await PostReceiptAsync(client, orderId, rowVersion, note, lines);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ReceiptDto>())!;
    }

    private static async Task<OrderDto> GetOrderAsync(HttpClient client, int id) =>
        (await client.GetFromJsonAsync<OrderDto>($"/api/purchase-orders/{id}"))!;

    private static async Task<IngredientDto> GetIngredientAsync(HttpClient client, int id) =>
        (await client.GetFromJsonAsync<IngredientDto>($"/api/ingredients/{id}"))!;

    private async Task<decimal> StockAsync(int ingredientId)
    {
        await using var ctx = db.CreateContext();
        return await ctx.Ingredients.Where(i => i.Id == ingredientId).Select(i => i.Stock).SingleAsync();
    }
}
