using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace InventoryApi.Tests;

/// <summary>
/// 叫貨單的整合測試（PR 2-2），透過真實 HTTP 請求驗證權限、狀態轉換與業務規則。
///
/// 規則摘要（詳見 docs/phase2-purchasing-design.md 3.1 節）：
/// - 店長建立自己門市的叫貨單；老闆不參與採購、不建單；員工可以查看（看不到金額），但不能建單
/// - 這個 PR 只有老闆能核准（店長在規則內自行核准是 PR 2-3）；核准時必須帶版本號，核准的就是自己看到的內容
/// - 待核准可以修改；已核准的單修改後退回待核准；待核准、已核准都可以取消
/// - 低於最低訂購量：食材設為「強制」就拒絕，否則照樣建立並附上提醒
///
/// 種子食材（總店）：高麗菜(1) 單價 0.05、最低訂購量 3000g；豬肉片(2) 單價 0.28、最低訂購量 2000g
/// 左營店：雞蛋(101)
/// </summary>
[Collection(DatabaseCollection.Name)]
public class PurchaseOrderTests(ApiFactory api)
{
    private const int HeadStoreId = 1;
    private const int Cabbage = 1;
    private const int Pork = 2;
    private const int OtherStoreEgg = 101;

    // ==================== 建立 ====================

    [Fact]
    public async Task 店長建立叫貨單_狀態為待核准_並記下當時的單價與金額()
    {
        var manager1 = await api.CreateClientAsAsync("manager1");

        var response = await manager1.PostAsJsonAsync("/api/purchase-orders",
            new OrderBody([new(Cabbage, 3000), new(Pork, 2000)], Note: "週末備貨"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var order = await response.Content.ReadFromJsonAsync<OrderDto>();
        Assert.Equal("Pending", order!.Status);
        Assert.Equal(HeadStoreId, order.StoreId);
        Assert.Equal("週末備貨", order.Note);
        Assert.Equal("manager1", order.Created.Username);
        Assert.Null(order.Approved);

        // 單價在建單當下複製到叫貨單上，之後食材漲價也不影響這張單的金額
        var cabbage = order.Lines.Single(l => l.IngredientId == Cabbage);
        Assert.Equal(("高麗菜", "g", 3000m, 0m, 0.05m, 150m), (cabbage.IngredientName, cabbage.Unit,
            cabbage.OrderedQty, cabbage.ReceivedQty, cabbage.UnitCost!.Value, cabbage.Amount!.Value));
        Assert.Equal(560m, order.Lines.Single(l => l.IngredientId == Pork).Amount);
        Assert.Equal(710m, order.TotalAmount);
        Assert.Empty(order.Warnings);   // 都達到最低訂購量
    }

    [Fact]
    public async Task 回應中的時間都標示為UTC_前端才不會差8小時()
    {
        var order = await CreateApprovedOrderAsync();
        var manager1 = await api.CreateClientAsAsync("manager1");

        // 從資料庫重新讀取的時間，C# 預設不知道它是 UTC，輸出的 JSON 會少了結尾的「Z」，
        // 前端會當成本地時間解析（台灣時間 14:00 建的單，畫面會顯示 06:00）
        var json = await manager1.GetStringAsync($"/api/purchase-orders/{order.Id}");
        var root = JsonDocument.Parse(json).RootElement;

        Assert.EndsWith("Z", root.GetProperty("created").GetProperty("at").GetString());    // DateTime
        Assert.EndsWith("Z", root.GetProperty("approved").GetProperty("at").GetString());   // DateTime?（可為 null 的欄位也要涵蓋）
    }

    [Fact]
    public async Task 員工不能建立叫貨單_回傳403()
    {
        // 老闆能否建單由系統設定決定（PR 2-3，見 ApprovalPolicyTests）；員工一律不能建單
        var staff = await api.CreateClientAsAsync("staff1");

        var byStaff = await staff.PostAsJsonAsync("/api/purchase-orders", new OrderBody([new(Cabbage, 3000)]));

        Assert.Equal(HttpStatusCode.Forbidden, byStaff.StatusCode);
    }

    [Fact]
    public async Task 品項不合法_回傳400()
    {
        var manager1 = await api.CreateClientAsAsync("manager1");

        async Task<HttpStatusCode> Post(object body) =>
            (await manager1.PostAsJsonAsync("/api/purchase-orders", body)).StatusCode;

        Assert.Equal(HttpStatusCode.BadRequest, await Post(new OrderBody([])));                                    // 沒有品項
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new { lines = new object?[] { null } }));              // 含 null 項目
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new { lines = (object[]?)null }));                     // 品項清單為 null（不能變成 500）
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new OrderBody([new(OtherStoreEgg, 100)])));            // 他店食材
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new OrderBody([new(Cabbage, 3000), new(Cabbage, 10)]))); // 重複食材
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new OrderBody([new(Cabbage, 0)])));                     // 數量為 0
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new OrderBody([new(Cabbage, 3000.001m)])));             // 超過小數 2 位
    }

    // ==================== 最低訂購量 ====================

    [Fact]
    public async Task 低於最低訂購量_只提醒的食材照樣建立並附上提醒()
    {
        var manager1 = await api.CreateClientAsAsync("manager1");

        // 高麗菜的最低訂購量 3000g，種子資料設為「只提醒」
        var response = await manager1.PostAsJsonAsync("/api/purchase-orders", new OrderBody([new(Cabbage, 1000)]));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var order = await response.Content.ReadFromJsonAsync<OrderDto>();
        Assert.True(Assert.Single(order!.Lines).BelowMinOrderQty);
        Assert.Contains("高麗菜", Assert.Single(order.Warnings));

        // 取消之後就不能再修改，提醒沒有意義，不再顯示（避免舊單看起來像有問題）
        var cancelled = await (await manager1.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/cancel", new { }))
            .Content.ReadFromJsonAsync<OrderDto>();
        Assert.Empty(cancelled!.Warnings);
        Assert.False(cancelled.Lines[0].BelowMinOrderQty);
    }

    [Fact]
    public async Task 低於最低訂購量_設為強制的食材回傳400_達到最低量則可以建立()
    {
        var ingredientId = await CreateIngredientAsync(minOrderQty: 100, enforceMinOrderQty: true);
        var manager1 = await api.CreateClientAsAsync("manager1");

        var below = await manager1.PostAsJsonAsync("/api/purchase-orders", new OrderBody([new(ingredientId, 50)]));
        var enough = await manager1.PostAsJsonAsync("/api/purchase-orders", new OrderBody([new(ingredientId, 100)]));

        Assert.Equal(HttpStatusCode.BadRequest, below.StatusCode);
        Assert.Equal(HttpStatusCode.Created, enough.StatusCode);
    }

    [Fact]
    public async Task 最低訂購量與強制設定只能由老闆修改_店長回送相同的值則允許()
    {
        var ingredientId = await CreateIngredientAsync(minOrderQty: 100, enforceMinOrderQty: true);
        var manager1 = await api.CreateClientAsAsync("manager1");
        var boss = await api.CreateClientAsAsync("boss");
        var current = await manager1.GetFromJsonAsync<IngredientDto>($"/api/ingredients/{ingredientId}");

        // 若店長能改成「只提醒」或把最低量改小，總部設的「強制」就形同虛設
        var turnOff = await manager1.PutAsJsonAsync($"/api/ingredients/{ingredientId}",
            IngredientUpdate(current!, minOrderQty: 100, enforce: false));
        var lower = await manager1.PutAsJsonAsync($"/api/ingredients/{ingredientId}",
            IngredientUpdate(current!, minOrderQty: 10, enforce: null));
        var same = await manager1.PutAsJsonAsync($"/api/ingredients/{ingredientId}",
            IngredientUpdate(current!, minOrderQty: 100, enforce: true));

        Assert.Equal(HttpStatusCode.Forbidden, turnOff.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, lower.StatusCode);
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);

        var afterManager = await same.Content.ReadFromJsonAsync<IngredientDto>();
        var byBoss = await boss.PutAsJsonAsync($"/api/ingredients/{ingredientId}",
            IngredientUpdate(afterManager!, minOrderQty: 10, enforce: false));
        Assert.Equal(HttpStatusCode.OK, byBoss.StatusCode);
        var updated = await byBoss.Content.ReadFromJsonAsync<IngredientDto>();
        Assert.Equal((10m, false), (updated!.MinOrderQty, updated.EnforceMinOrderQty));
    }

    [Fact]
    public async Task 修改食材時沒帶最低訂購量_保留原值_店長不帶也允許()
    {
        var ingredientId = await CreateIngredientAsync(minOrderQty: 100, enforceMinOrderQty: true);
        var boss = await api.CreateClientAsAsync("boss");
        var manager1 = await api.CreateClientAsAsync("manager1");
        var current = await boss.GetFromJsonAsync<IngredientDto>($"/api/ingredients/{ingredientId}");

        // 若沒帶就當成 0：老闆只是改庫存，最低訂購量卻被歸零，「強制」規則等於失效
        var byBoss = await boss.PutAsJsonAsync($"/api/ingredients/{ingredientId}",
            new { name = current!.Name, unit = "g", stock = 5m, safetyStock = 0m, rowVersion = current.RowVersion });
        Assert.Equal(HttpStatusCode.OK, byBoss.StatusCode);
        var afterBoss = await byBoss.Content.ReadFromJsonAsync<IngredientDto>();
        Assert.Equal(100m, afterBoss!.MinOrderQty);

        var byManager = await manager1.PutAsJsonAsync($"/api/ingredients/{ingredientId}",
            new { name = current.Name, unit = "g", stock = 8m, safetyStock = 0m, rowVersion = afterBoss.RowVersion });
        Assert.Equal(HttpStatusCode.OK, byManager.StatusCode);
    }

    // ==================== 核准 ====================

    [Fact]
    public async Task 總部在建單後才改為強制_低於最低量的單不能核准_改到最低量後才能核准()
    {
        var ingredientId = await CreateIngredientAsync(minOrderQty: 100, enforceMinOrderQty: false);
        var manager1 = await api.CreateClientAsAsync("manager1");
        var boss = await api.CreateClientAsAsync("boss");
        var order = await (await manager1.PostAsJsonAsync("/api/purchase-orders",
            new OrderBody([new(ingredientId, 50)]))).Content.ReadFromJsonAsync<OrderDto>();   // 當時只提醒

        // 總部之後改成強制：核准後就會送給供應商，低於最低量的單供應商不會接
        var ingredient = await boss.GetFromJsonAsync<IngredientDto>($"/api/ingredients/{ingredientId}");
        await boss.PutAsJsonAsync($"/api/ingredients/{ingredientId}", IngredientUpdate(ingredient!, minOrderQty: 100, enforce: true));
        var blocked = await boss.PostAsJsonAsync($"/api/purchase-orders/{order!.Id}/approve", new { rowVersion = order.RowVersion });

        var fixedOrder = await (await manager1.PutAsJsonAsync($"/api/purchase-orders/{order.Id}",
            new OrderBody([new(ingredientId, 100)], RowVersion: order.RowVersion))).Content.ReadFromJsonAsync<OrderDto>();
        var approved = await boss.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/approve", new { rowVersion = fixedOrder!.RowVersion });

        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
    }

    [Fact]
    public async Task 老闆核准待核准的叫貨單_記錄核准者與時間()
    {
        var order = await CreateOrderAsync();
        var boss = await api.CreateClientAsAsync("boss");

        var response = await boss.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/approve", new { rowVersion = order.RowVersion });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var approved = await response.Content.ReadFromJsonAsync<OrderDto>();
        Assert.Equal("Approved", approved!.Status);
        Assert.Equal("boss", approved.Approved!.Username);
        Assert.True(approved.Approved.At >= approved.Created.At);
    }

    [Fact]
    public async Task 門市沒有核准規則時_店長不能核准_回傳403()
    {
        // 總店（種子門市）沒有設定核准規則，一律需要老闆核准（PR 2-3）；
        // 設定規則的測試都在各自的測試門市進行，不會改變這個前提（見 ApprovalPolicyTests）
        var order = await CreateOrderAsync();
        var manager1 = await api.CreateClientAsAsync("manager1");

        var response = await manager1.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/approve", new { rowVersion = order.RowVersion });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task 核准時用的是舊版本_回傳409_老闆不會核准到沒看過的內容()
    {
        var order = await CreateOrderAsync();   // 老闆看到的版本：高麗菜 3000
        var manager1 = await api.CreateClientAsAsync("manager1");
        var boss = await api.CreateClientAsAsync("boss");

        // 老闆看完、按下核准之前，店長把數量改成 30000
        await manager1.PutAsJsonAsync($"/api/purchase-orders/{order.Id}",
            new OrderBody([new(Cabbage, 30000)], RowVersion: order.RowVersion));
        var stale = await boss.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/approve", new { rowVersion = order.RowVersion });
        var missing = await boss.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/approve", new { });

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        var current = await boss.GetFromJsonAsync<OrderDto>($"/api/purchase-orders/{order.Id}");
        Assert.Equal("Pending", current!.Status);
    }

    // ==================== 修改 ====================

    [Fact]
    public async Task 店長修改待核准的叫貨單_品項整份取代並記錄修改者()
    {
        var order = await CreateOrderAsync();   // 高麗菜 3000
        var manager1 = await api.CreateClientAsAsync("manager1");

        var response = await manager1.PutAsJsonAsync($"/api/purchase-orders/{order.Id}",
            new OrderBody([new(Pork, 2500)], Note: "改叫豬肉", RowVersion: order.RowVersion));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<OrderDto>();
        var line = Assert.Single(updated!.Lines);
        Assert.Equal((Pork, 2500m), (line.IngredientId, line.OrderedQty));
        Assert.Equal("改叫豬肉", updated.Note);
        Assert.Equal("manager1", updated.Updated!.Username);
        Assert.Equal("Pending", updated.Status);
    }

    [Fact]
    public async Task 修改已核准的叫貨單_退回待核准且清除核准紀錄()
    {
        var approved = await CreateApprovedOrderAsync();
        var manager1 = await api.CreateClientAsAsync("manager1");

        var response = await manager1.PutAsJsonAsync($"/api/purchase-orders/{approved.Id}",
            new OrderBody([new(Cabbage, 6000)], RowVersion: approved.RowVersion));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<OrderDto>();
        Assert.Equal("Pending", updated!.Status);   // 內容變了，要重新核准
        Assert.Null(updated.Approved);
    }

    [Fact]
    public async Task 修改叫貨單_沒帶版本號回傳400_用舊版本號回傳409_老闆修改後直接核准()
    {
        var order = await CreateOrderAsync();
        var manager1 = await api.CreateClientAsAsync("manager1");
        var boss = await api.CreateClientAsAsync("boss");

        var first = await manager1.PutAsJsonAsync($"/api/purchase-orders/{order.Id}",
            new OrderBody([new(Cabbage, 4000)], RowVersion: order.RowVersion));
        var stale = await manager1.PutAsJsonAsync($"/api/purchase-orders/{order.Id}",
            new OrderBody([new(Cabbage, 5000)], RowVersion: order.RowVersion));
        var missing = await manager1.PutAsJsonAsync($"/api/purchase-orders/{order.Id}",
            new OrderBody([new(Cabbage, 5000)]));
        var byBoss = await boss.PutAsJsonAsync($"/api/purchase-orders/{order.Id}",
            new OrderBody([new(Cabbage, 5000)], RowVersion: (await first.Content.ReadFromJsonAsync<OrderDto>())!.RowVersion));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        // 老闆可以建單時（系統設定預設開啟）也可以修改；老闆本身就是核准者，修改後直接核准（PR 2-3）
        Assert.Equal(HttpStatusCode.OK, byBoss.StatusCode);
        Assert.Equal("Approved", (await byBoss.Content.ReadFromJsonAsync<OrderDto>())!.Status);
    }

    // ==================== 取消 ====================

    [Fact]
    public async Task 店長可以取消待核准的單_老闆可以取消已核准的單_並記錄原因()
    {
        var pending = await CreateOrderAsync();
        var approved = await CreateApprovedOrderAsync();
        var manager1 = await api.CreateClientAsAsync("manager1");
        var boss = await api.CreateClientAsAsync("boss");

        var byManager = await manager1.PostAsJsonAsync($"/api/purchase-orders/{pending.Id}/cancel", new { reason = "數量算錯" });
        var byBoss = await boss.PostAsJsonAsync($"/api/purchase-orders/{approved.Id}/cancel", new { reason = "供應商缺貨" });

        Assert.Equal(HttpStatusCode.OK, byManager.StatusCode);
        Assert.Equal(HttpStatusCode.OK, byBoss.StatusCode);
        var cancelled = await byManager.Content.ReadFromJsonAsync<OrderDto>();
        Assert.Equal(("Cancelled", "數量算錯", "manager1"), (cancelled!.Status, cancelled.CancelReason, cancelled.Cancelled!.Username));
    }

    [Fact]
    public async Task 已取消的叫貨單不能再核准修改或取消_回傳409()
    {
        var order = await CreateOrderAsync();
        var manager1 = await api.CreateClientAsAsync("manager1");
        var boss = await api.CreateClientAsAsync("boss");
        var cancelled = await (await manager1.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/cancel", new { }))
            .Content.ReadFromJsonAsync<OrderDto>();

        var approve = await boss.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/approve", new { rowVersion = cancelled!.RowVersion });
        var update = await manager1.PutAsJsonAsync($"/api/purchase-orders/{order.Id}",
            new OrderBody([new(Cabbage, 3000)], RowVersion: cancelled.RowVersion));
        var cancelAgain = await manager1.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/cancel", new { });

        Assert.Equal(HttpStatusCode.Conflict, approve.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, update.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, cancelAgain.StatusCode);
    }

    [Fact]
    public async Task 取消時不帶任何內容_也可以取消()
    {
        // 取消原因是選填：前端的「取消」按鈕可能只送出 POST，不帶 body
        var order = await CreateOrderAsync();
        var manager1 = await api.CreateClientAsAsync("manager1");

        var response = await manager1.PostAsync($"/api/purchase-orders/{order.Id}/cancel", content: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Cancelled", (await response.Content.ReadFromJsonAsync<OrderDto>())!.Status);
    }

    [Fact]
    public async Task 員工不能取消叫貨單_回傳403()
    {
        var order = await CreateOrderAsync();
        var staff = await api.CreateClientAsAsync("staff1");

        var response = await staff.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/cancel", new { });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // ==================== 查詢與門市隔離 ====================

    [Fact]
    public async Task 員工可以查看自己門市的叫貨單_但看不到單價與金額()
    {
        var order = await CreateOrderAsync();
        var staff = await api.CreateClientAsAsync("staff1");

        var single = await staff.GetFromJsonAsync<OrderDto>($"/api/purchase-orders/{order.Id}");
        var list = await staff.GetFromJsonAsync<List<OrderDto>>("/api/purchase-orders");

        // 現場驗收要看品項與數量；單價、金額屬於財務資訊（沿用 PR 2-1 員工看不到單價的原則）
        Assert.Equal(3000m, Assert.Single(single!.Lines).OrderedQty);
        Assert.Null(single.Lines[0].UnitCost);
        Assert.Null(single.Lines[0].Amount);
        Assert.Null(single.TotalAmount);
        Assert.All(list!, o => Assert.Null(o.TotalAmount));
    }

    [Fact]
    public async Task 店長只看得到自己門市的叫貨單_老闆看得到全部_並可依狀態篩選()
    {
        var manager2 = await api.CreateClientAsAsync("manager2");
        var otherStoreOrder = await (await manager2.PostAsJsonAsync("/api/purchase-orders",
            new OrderBody([new(OtherStoreEgg, 100)]))).Content.ReadFromJsonAsync<OrderDto>();
        var cancelled = await CreateOrderAsync();
        var manager1 = await api.CreateClientAsAsync("manager1");
        var boss = await api.CreateClientAsAsync("boss");
        await manager1.PostAsJsonAsync($"/api/purchase-orders/{cancelled.Id}/cancel", new { });

        var managerList = await manager1.GetFromJsonAsync<List<OrderDto>>("/api/purchase-orders");
        var otherStore = await manager1.GetAsync($"/api/purchase-orders/{otherStoreOrder!.Id}");
        var cancelOther = await manager1.PostAsJsonAsync($"/api/purchase-orders/{otherStoreOrder.Id}/cancel", new { });
        var bossList = await boss.GetFromJsonAsync<List<OrderDto>>("/api/purchase-orders");
        var cancelledOnly = await boss.GetFromJsonAsync<List<OrderDto>>("/api/purchase-orders?status=Cancelled");
        var invalidStatus = await boss.GetAsync("/api/purchase-orders?status=NoSuchStatus");

        Assert.All(managerList!, o => Assert.Equal(HeadStoreId, o.StoreId));
        Assert.Equal(HttpStatusCode.NotFound, otherStore.StatusCode);   // 他店的單：不透露是否存在
        Assert.Equal(HttpStatusCode.NotFound, cancelOther.StatusCode);
        Assert.Contains(bossList!, o => o.Id == otherStoreOrder.Id);
        Assert.Contains(bossList!, o => o.Id == cancelled.Id);
        Assert.All(cancelledOnly!, o => Assert.Equal("Cancelled", o.Status));
        Assert.Contains(cancelledOnly!, o => o.Id == cancelled.Id);
        Assert.Equal(HttpStatusCode.BadRequest, invalidStatus.StatusCode);
    }

    [Fact]
    public async Task 列表有筆數上限_預設50筆_可用take調整_超出範圍回傳400()
    {
        await CreateOrderAsync();
        await CreateOrderAsync();
        var boss = await api.CreateClientAsAsync("boss");

        // 營運久了單據會很多，不限筆數的話回應會越來越慢（完整分頁留到階段 3 的前端）
        var one = await boss.GetFromJsonAsync<List<OrderDto>>("/api/purchase-orders?take=1");
        var tooMany = await boss.GetAsync("/api/purchase-orders?take=201");
        var zero = await boss.GetAsync("/api/purchase-orders?take=0");

        Assert.Single(one!);
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, zero.StatusCode);
    }

    // ==================== 與食材的關聯 ====================

    [Fact]
    public async Task 已用於叫貨單的食材不能刪除_回傳409()
    {
        var ingredientId = await CreateIngredientAsync(minOrderQty: 0, enforceMinOrderQty: false);
        var manager1 = await api.CreateClientAsAsync("manager1");
        var boss = await api.CreateClientAsAsync("boss");
        await manager1.PostAsJsonAsync("/api/purchase-orders", new OrderBody([new(ingredientId, 10)]));

        // 由老闆刪除（這個食材有總部設定的單價，店長本來就不能刪，見下一個測試）
        var response = await boss.DeleteAsync($"/api/ingredients/{ingredientId}");

        // 刪掉的話，叫貨單上會出現「不存在的食材」，之後的收貨也無法入庫
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task 總部管理的食材_店長不能改名()
    {
        var managed = await CreateIngredientAsync(minOrderQty: 100, enforceMinOrderQty: true);
        var manager1 = await api.CreateClientAsAsync("manager1");
        var current = await manager1.GetFromJsonAsync<IngredientDto>($"/api/ingredients/{managed}");

        // 若能改名，店長就能「把舊的改名、再新增一個同名的」：新食材不強制、單價 0，總部的設定失效
        var renamed = await manager1.PutAsJsonAsync($"/api/ingredients/{managed}", new
        {
            name = current!.Name + "(舊)", unit = "g", stock = current.Stock, safetyStock = current.SafetyStock,
            rowVersion = current.RowVersion,
        });

        Assert.Equal(HttpStatusCode.Forbidden, renamed.StatusCode);
    }

    [Fact]
    public async Task 店長自己建的食材_可以修改名稱與最低訂購量()
    {
        // 店長自建的食材沒有總部設定（單價 0、不強制），店長可以完整管理，打錯也能自己修正
        var manager1 = await api.CreateClientAsAsync("manager1");
        var name = $"店長自建-{Guid.NewGuid():N}"[..20];
        var created = await (await manager1.PostAsJsonAsync("/api/ingredients",
                new { name, unit = "g", stock = 1m, safetyStock = 0m, minOrderQty = 30m }))
            .Content.ReadFromJsonAsync<IngredientDto>();

        var response = await manager1.PutAsJsonAsync($"/api/ingredients/{created!.Id}", new
        {
            name = name + "改", unit = "g", stock = 1m, safetyStock = 0m, minOrderQty = 3m, rowVersion = created.RowVersion,
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3m, (await response.Content.ReadFromJsonAsync<IngredientDto>())!.MinOrderQty);
    }

    [Fact]
    public async Task 總部設定過供應商條件的食材_店長不能刪除_老闆可以()
    {
        var enforced = await CreateIngredientAsync(minOrderQty: 100, enforceMinOrderQty: true);   // 單價 0.1、強制
        var manager1 = await api.CreateClientAsAsync("manager1");
        var boss = await api.CreateClientAsAsync("boss");

        // 若店長能刪除，就能「刪掉再用同名重建」：新食材不強制、單價 0，總部的設定全部失效
        var byManager = await manager1.DeleteAsync($"/api/ingredients/{enforced}");
        var byBoss = await boss.DeleteAsync($"/api/ingredients/{enforced}");

        Assert.Equal(HttpStatusCode.Forbidden, byManager.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, byBoss.StatusCode);
    }

    // ---------- 測試輔助 ----------

    private record LineBody(int IngredientId, decimal Quantity);
    private record OrderBody(List<LineBody> Lines, string? Note = null, string? RowVersion = null);
    private record StampDto(int UserId, string Username, DateTime At);
    private record LineDto(int IngredientId, string IngredientName, string Unit, decimal OrderedQty, decimal ReceivedQty,
        decimal? UnitCost, decimal? Amount, bool BelowMinOrderQty);
    private record OrderDto(int Id, int StoreId, string Status, string? Note, StampDto Created, StampDto? Updated,
        StampDto? Approved, StampDto? Cancelled, string? CancelReason, List<LineDto> Lines, decimal? TotalAmount,
        List<string> Warnings, string RowVersion);
    private record IngredientDto(int Id, string Name, string Unit, decimal Stock, decimal SafetyStock,
        decimal MinOrderQty, bool EnforceMinOrderQty, string RowVersion);

    /// <summary>總店店長建立一張待核准的叫貨單：高麗菜 3000g（剛好達到最低訂購量）</summary>
    private async Task<OrderDto> CreateOrderAsync()
    {
        var manager1 = await api.CreateClientAsAsync("manager1");
        var response = await manager1.PostAsJsonAsync("/api/purchase-orders", new OrderBody([new(Cabbage, 3000)]));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OrderDto>())!;
    }

    private async Task<OrderDto> CreateApprovedOrderAsync()
    {
        var order = await CreateOrderAsync();
        var boss = await api.CreateClientAsAsync("boss");
        var response = await boss.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/approve", new { rowVersion = order.RowVersion });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OrderDto>())!;
    }

    /// <summary>由老闆在總店建立一個食材（最低訂購量與強制設定只有老闆能決定）</summary>
    private async Task<int> CreateIngredientAsync(decimal minOrderQty, bool enforceMinOrderQty)
    {
        var boss = await api.CreateClientAsAsync("boss");
        var response = await boss.PostAsJsonAsync("/api/ingredients", new
        {
            name = $"叫貨測試-{Guid.NewGuid():N}"[..20], unit = "g", stock = 0m, safetyStock = 0m,
            minOrderQty, enforceMinOrderQty, unitCost = 0.1m, storeId = HeadStoreId,
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<IngredientDto>())!.Id;
    }

    /// <summary>修改食材的請求：其他欄位沿用目前的值；enforce 為 null 代表不送這個欄位</summary>
    private static object IngredientUpdate(IngredientDto current, decimal minOrderQty, bool? enforce) => enforce is null
        ? new { name = current.Name, unit = current.Unit, stock = current.Stock, safetyStock = current.SafetyStock,
                minOrderQty, rowVersion = current.RowVersion }
        : new { name = current.Name, unit = current.Unit, stock = current.Stock, safetyStock = current.SafetyStock,
                minOrderQty, enforceMinOrderQty = enforce, rowVersion = current.RowVersion };
}
