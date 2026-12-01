using System.Net;
using System.Net.Http.Json;
using InventoryApi.Services;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Tests;

/// <summary>
/// 核准規則與系統設定的整合測試（PR 2-3），透過真實 HTTP 請求驗證。
///
/// 規則摘要（設計文件 3.2、3.7）：
/// - 核准只看金額：單張上限以內店長可自行核准；超過、本週累計超過每週上限、含單價 0 的食材、沒有規則，都要老闆核准
/// - 規則由老闆設定，可一次套用多家門市；活動規則在期間內優先，到期自動回到平常規則
/// - 核准層級在建單（或修改）時判斷並固定，之後改規則不影響已建立的單
/// - 系統設定「老闆可以建叫貨單」預設開啟，老闆建的單直接核准（給單店的小餐廳）
///
/// 每個測試都在自己的測試門市進行（TestStores），不影響其他測試。
/// 測試門市的食材單價設為每公克 1 元，叫貨數量就等於金額，方便閱讀。
/// </summary>
[Collection(DatabaseCollection.Name)]
public class ApprovalPolicyTests(DatabaseFixture db, ApiFactory api)
{
    // ==================== 規則管理 ====================

    [Fact]
    public async Task 老闆一次替多家門市建立活動規則_每家門市各一筆()
    {
        var (storeA, _) = await TestStores.CreateStoreWithManagerAsync(db);
        var (storeB, _) = await TestStores.CreateStoreWithManagerAsync(db);
        var boss = await api.CreateClientAsAsync("boss");

        // 例如台北的所有門市一起推出限定餐點：老闆設定一次就好
        var response = await boss.PostAsJsonAsync("/api/approval-policies",
            Campaign([storeA, storeB], from: 0, to: 30, maxOrder: 12000, name: "台北限定餐點"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<List<PolicyDto>>();
        Assert.Equal([storeA, storeB], created!.Select(p => p.StoreId).Order());
        Assert.All(created!, p => Assert.Equal((12000m, "台北限定餐點"), (p.MaxOrderAmount, p.Name)));
    }

    [Fact]
    public async Task 店長只能查看自己門市的規則_不能建立修改或刪除()
    {
        var (storeA, managerA) = await TestStores.CreateStoreWithManagerAsync(db);
        var (storeB, _) = await TestStores.CreateStoreWithManagerAsync(db);
        var boss = await api.CreateClientAsAsync("boss");
        var policyA = await CreatePolicyAsync(boss, Default([storeA], maxOrder: 5000));
        await CreatePolicyAsync(boss, Default([storeB], maxOrder: 5000));
        var manager = await api.CreateClientAsAsync(managerA);

        // 下單的人不能改自己的核准門檻
        var create = await manager.PostAsJsonAsync("/api/approval-policies", Default([storeA], maxOrder: 999999));
        var update = await manager.PutAsJsonAsync($"/api/approval-policies/{policyA.Id}",
            new { maxOrderAmount = 999999m, rowVersion = policyA.RowVersion });
        var delete = await manager.DeleteAsync($"/api/approval-policies/{policyA.Id}");
        var list = await manager.GetFromJsonAsync<List<PolicyDto>>("/api/approval-policies");

        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, update.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
        Assert.Equal(policyA.Id, Assert.Single(list!).Id);   // 只看得到自己門市的規則
    }

    [Fact]
    public async Task 平常規則每家門市只能一條_活動期間重疊回傳409_批次中任一門市衝突則整批不建立()
    {
        var (storeA, _) = await TestStores.CreateStoreWithManagerAsync(db);
        var (storeB, _) = await TestStores.CreateStoreWithManagerAsync(db);
        var boss = await api.CreateClientAsAsync("boss");
        await CreatePolicyAsync(boss, Default([storeA], maxOrder: 5000));
        await CreatePolicyAsync(boss, Campaign([storeA], from: 10, to: 20, maxOrder: 8000));

        var secondDefault = await boss.PostAsJsonAsync("/api/approval-policies", Default([storeA], maxOrder: 6000));
        // 第 20 天與既有活動重疊：同一天有兩條活動規則，系統無法判斷要套用哪一條
        var overlapping = await boss.PostAsJsonAsync("/api/approval-policies", Campaign([storeA], from: 20, to: 25, maxOrder: 9000));
        // B 店沒有衝突，但 A 店有：整批都不建立，避免老闆以為全部設定成功
        var batch = await boss.PostAsJsonAsync("/api/approval-policies", Campaign([storeB, storeA], from: 15, to: 16, maxOrder: 9000));
        var storeBPolicies = (await boss.GetFromJsonAsync<List<PolicyDto>>("/api/approval-policies"))!
            .Where(p => p.StoreId == storeB);

        Assert.Equal(HttpStatusCode.Conflict, secondDefault.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, overlapping.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, batch.StatusCode);
        Assert.Empty(storeBPolicies);
    }

    [Fact]
    public async Task 規則內容不合法_回傳400()
    {
        var (store, _) = await TestStores.CreateStoreWithManagerAsync(db);
        var boss = await api.CreateClientAsAsync("boss");
        var today = Today();

        async Task<HttpStatusCode> Post(object body) => (await boss.PostAsJsonAsync("/api/approval-policies", body)).StatusCode;

        Assert.Equal(HttpStatusCode.BadRequest, await Post(new { storeIds = new[] { store }, maxOrderAmount = 5000m, startDate = today }));   // 只填開始日
        Assert.Equal(HttpStatusCode.BadRequest, await Post(Campaign([store], from: 5, to: 1, maxOrder: 5000)));                              // 結束早於開始
        Assert.Equal(HttpStatusCode.BadRequest, await Post(Default([store], maxOrder: 5000) with { MaxWeeklyAmount = 4000 }));               // 週上限小於單張上限
        Assert.Equal(HttpStatusCode.BadRequest, await Post(Default([store], maxOrder: 5000) with { OverReceiptTolerancePercent = 101 }));    // 容差超過 100%
        Assert.Equal(HttpStatusCode.BadRequest, await Post(Default([], maxOrder: 5000)));                                                    // 沒有門市
        Assert.Equal(HttpStatusCode.BadRequest, await Post(Default([99999], maxOrder: 5000)));                                               // 門市不存在
        Assert.Equal(HttpStatusCode.BadRequest, await Post(Default([store], maxOrder: -1)));                                                 // 金額為負
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new { storeIds = (int[]?)null, maxOrderAmount = 5000m }));                       // 門市清單為 null（不能變成 500）
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new { storeIds = new[] { store } }));                                             // 沒送單張上限（不能當成 0）
    }

    [Fact]
    public async Task 老闆可以修改與刪除規則_修改需帶版本號()
    {
        var (store, _) = await TestStores.CreateStoreWithManagerAsync(db);
        var boss = await api.CreateClientAsAsync("boss");
        var policy = await CreatePolicyAsync(boss, Default([store], maxOrder: 5000));

        var updated = await boss.PutAsJsonAsync($"/api/approval-policies/{policy.Id}",
            new { maxOrderAmount = 7000m, overReceiptTolerancePercent = 5m, rowVersion = policy.RowVersion });
        var updatedPolicy = await updated.Content.ReadFromJsonAsync<PolicyDto>();
        var stale = await boss.PutAsJsonAsync($"/api/approval-policies/{policy.Id}",
            new { maxOrderAmount = 8000m, overReceiptTolerancePercent = 5m, rowVersion = policy.RowVersion });
        // PUT 是整份取代：漏送單張上限或超收容差的話，不能悄悄變成 0
        var missingAmount = await boss.PutAsJsonAsync($"/api/approval-policies/{policy.Id}",
            new { overReceiptTolerancePercent = 5m, rowVersion = updatedPolicy!.RowVersion });
        var missingTolerance = await boss.PutAsJsonAsync($"/api/approval-policies/{policy.Id}",
            new { maxOrderAmount = 7000m, rowVersion = updatedPolicy.RowVersion });

        // 刪除也要比對版本號（以 HTTP 標準的 If-Match 標頭帶入）：不能刪掉一條剛被別人改過、自己沒看過的規則
        var deleteWithoutVersion = await DeletePolicyAsync(boss, policy.Id, rowVersion: null);
        var deleteStale = await DeletePolicyAsync(boss, policy.Id, policy.RowVersion);
        // 弱 ETag（W/"..."）依 HTTP 規範不能用在 If-Match 的比對上，要明確告訴前端只接受單一強 ETag
        var weakRequest = new HttpRequestMessage(HttpMethod.Delete, $"/api/approval-policies/{policy.Id}");
        weakRequest.Headers.TryAddWithoutValidation("If-Match", $"W/\"{updatedPolicy.RowVersion}\"");
        var deleteWeak = await boss.SendAsync(weakRequest);
        var weakProblem = await deleteWeak.Content.ReadAsStringAsync();
        var deleted = await DeletePolicyAsync(boss, policy.Id, updatedPolicy.RowVersion);

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal((7000m, 5m), (updatedPolicy.MaxOrderAmount, updatedPolicy.OverReceiptTolerancePercent));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missingAmount.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missingTolerance.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionRequired, deleteWithoutVersion.StatusCode);   // 428
        Assert.Equal(HttpStatusCode.Conflict, deleteStale.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, deleteWeak.StatusCode);
        Assert.Contains("強 ETag", weakProblem);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [Fact]
    public async Task 刪除規則後_已建立的單版本號不變_仍可用原本的版本號核准_也可以重建平常規則()
    {
        var (store, managerName, ingredient) = await SetUpStoreAsync(Default([], maxOrder: 5000));
        var boss = await api.CreateClientAsAsync("boss");
        var manager = await api.CreateClientAsAsync(managerName);
        var order = await CreateOrderAsync(manager, ingredient, 3000);
        var policy = (await boss.GetFromJsonAsync<List<PolicyDto>>("/api/approval-policies"))!.Single(p => p.StoreId == store);

        // 刪除規則不應該「修改」套用過它的叫貨單：否則正在檢視這張單的人按核准，會得到「已被修改」的 409
        var deleted = await DeletePolicyAsync(boss, policy.Id, policy.RowVersion);
        var approve = await manager.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/approve", new { rowVersion = order.RowVersion });
        var recreate = await boss.PostAsJsonAsync("/api/approval-policies", Default([store], maxOrder: 6000));
        var visible = (await boss.GetFromJsonAsync<List<PolicyDto>>("/api/approval-policies"))!.Where(p => p.StoreId == store);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        Assert.Equal(HttpStatusCode.Created, recreate.StatusCode);   // 刪除後可以再建一條平常規則
        Assert.Equal(6000m, Assert.Single(visible).MaxOrderAmount); // 已刪除的規則不再出現在清單
    }

    [Fact]
    public async Task 同時建立兩條期間重疊的活動規則_只有一條會成功()
    {
        // 老闆連按兩次送出，或兩個分頁同時操作。重複 5 輪：兩個請求真的同時送出，每輪都必須只有一條成功
        for (var round = 0; round < 5; round++)
        {
            var (store, _) = await TestStores.CreateStoreWithManagerAsync(db);
            var boss = await api.CreateClientAsAsync("boss");

            var responses = await Task.WhenAll(
                boss.PostAsJsonAsync("/api/approval-policies", Campaign([store], from: 0, to: 10, maxOrder: 8000)),
                boss.PostAsJsonAsync("/api/approval-policies", Campaign([store], from: 5, to: 15, maxOrder: 9000)));

            Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        }
    }

    // ==================== 核准流程 ====================

    [Fact]
    public async Task 金額在規則內_店長可以自行核准()
    {
        var (store, managerName, ingredient) = await SetUpStoreAsync(Default([], maxOrder: 5000));
        var manager = await api.CreateClientAsAsync(managerName);

        var order = await CreateOrderAsync(manager, ingredient, 3000);
        var approve = await manager.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/approve", new { rowVersion = order.RowVersion });

        Assert.Equal("Manager", order.ApprovalLevel);
        Assert.Contains("平常規則", order.ApprovalReason);
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        Assert.Equal(managerName, (await approve.Content.ReadFromJsonAsync<OrderDto>())!.Approved!.Username);
    }

    [Fact]
    public async Task 超過單張上限_需要老闆核准_店長核准回傳403_老闆可以()
    {
        var (_, managerName, ingredient) = await SetUpStoreAsync(Default([], maxOrder: 5000));
        var manager = await api.CreateClientAsAsync(managerName);
        var boss = await api.CreateClientAsAsync("boss");

        var order = await CreateOrderAsync(manager, ingredient, 6000);
        var byManager = await manager.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/approve", new { rowVersion = order.RowVersion });
        var byBoss = await boss.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/approve", new { rowVersion = order.RowVersion });

        Assert.Equal("Owner", order.ApprovalLevel);
        Assert.Contains("超過單張上限", order.ApprovalReason);
        Assert.Equal(HttpStatusCode.Forbidden, byManager.StatusCode);
        Assert.Equal(HttpStatusCode.OK, byBoss.StatusCode);
    }

    [Fact]
    public async Task 拆成多張小單_本週累計超過每週上限的那張需要老闆核准()
    {
        await WeekBoundary.AvoidAsync();   // 本週累計的測試：避開台灣時間週一 00:00 的週界
        // 單張上限 5,000、每週上限 12,000：三張 5,000 元的單，第三張會讓本週累計到 15,000
        var (_, managerName, ingredient) = await SetUpStoreAsync(Default([], maxOrder: 5000) with { MaxWeeklyAmount = 12000 });
        var manager = await api.CreateClientAsAsync(managerName);

        var first = await CreateOrderAsync(manager, ingredient, 5000);
        var second = await CreateOrderAsync(manager, ingredient, 5000);   // 第一張還沒核准，也要計入（否則先建好再一起核准就能繞過）
        var third = await CreateOrderAsync(manager, ingredient, 5000);

        Assert.Equal(["Manager", "Manager", "Owner"], new[] { first, second, third }.Select(o => o.ApprovalLevel));
        Assert.Contains("每週上限", third.ApprovalReason);
    }

    [Fact]
    public async Task 同時送出兩張單_只有一張能在每週上限內_不能靠同時送出繞過()
    {
        await WeekBoundary.AvoidAsync();   // 本週累計的測試：避開台灣時間週一 00:00 的週界
        // 每週上限 800：兩張 500 元的單只有一張能由店長核准。
        // 若兩個請求同時讀到「本週累計 0」，兩張都會被判定為店長可核准。重複 5 輪，每輪都必須只有一張是 Manager
        for (var round = 0; round < 5; round++)
        {
            var (_, managerName, ingredient) = await SetUpStoreAsync(Default([], maxOrder: 500) with { MaxWeeklyAmount = 800 });
            var manager = await api.CreateClientAsAsync(managerName);

            var orders = await Task.WhenAll(CreateOrderAsync(manager, ingredient, 500), CreateOrderAsync(manager, ingredient, 500));

            Assert.Equal(["Manager", "Owner"], orders.Select(o => o.ApprovalLevel).Order());
        }
    }

    [Fact]
    public async Task 已取消的單不計入本週累計()
    {
        await WeekBoundary.AvoidAsync();   // 本週累計的測試：避開台灣時間週一 00:00 的週界
        var (_, managerName, ingredient) = await SetUpStoreAsync(Default([], maxOrder: 5000) with { MaxWeeklyAmount = 8000 });
        var manager = await api.CreateClientAsAsync(managerName);

        var cancelled = await CreateOrderAsync(manager, ingredient, 5000);
        await manager.PostAsJsonAsync($"/api/purchase-orders/{cancelled.Id}/cancel", new { });
        var next = await CreateOrderAsync(manager, ingredient, 5000);

        Assert.Equal("Manager", next.ApprovalLevel);
    }

    [Fact]
    public async Task 含單價為0的食材_需要老闆核准()
    {
        var (store, managerName, _) = await SetUpStoreAsync(Default([], maxOrder: 5000));
        var manager = await api.CreateClientAsAsync(managerName);
        // 店長自己新增的食材，單價是 0（只有總部能設定單價）
        var zeroCost = await (await manager.PostAsJsonAsync("/api/ingredients",
                new { name = $"店長自建-{Guid.NewGuid():N}"[..20], unit = "g", stock = 0m, safetyStock = 0m }))
            .Content.ReadFromJsonAsync<IdDto>();

        var order = await CreateOrderAsync(manager, zeroCost!.Id, 100);

        Assert.Equal("Owner", order.ApprovalLevel);
        Assert.Contains("單價", order.ApprovalReason);
    }

    [Fact]
    public async Task 門市沒有規則_需要老闆核准()
    {
        var (_, managerName, ingredient) = await SetUpStoreAsync(policy: null);
        var manager = await api.CreateClientAsAsync(managerName);

        var order = await CreateOrderAsync(manager, ingredient, 1);

        Assert.Equal("Owner", order.ApprovalLevel);
        Assert.Contains("沒有設定核准規則", order.ApprovalReason);
    }

    [Fact]
    public async Task 活動期間套用活動規則的上限()
    {
        var (store, managerName, ingredient) = await SetUpStoreAsync(Default([], maxOrder: 5000));
        var boss = await api.CreateClientAsAsync("boss");
        await CreatePolicyAsync(boss, Campaign([store], from: -1, to: 1, maxOrder: 12000, name: "限定餐點"));
        var manager = await api.CreateClientAsAsync(managerName);

        var order = await CreateOrderAsync(manager, ingredient, 10000);   // 超過平常的 5,000，但在活動的 12,000 以內

        Assert.Equal("Manager", order.ApprovalLevel);
        Assert.Contains("限定餐點", order.ApprovalReason);
    }

    [Fact]
    public async Task 老闆修改規則後_已建立的單維持原本的判斷()
    {
        var (store, managerName, ingredient) = await SetUpStoreAsync(Default([], maxOrder: 5000));
        var boss = await api.CreateClientAsAsync("boss");
        var manager = await api.CreateClientAsAsync(managerName);
        var order = await CreateOrderAsync(manager, ingredient, 4000);
        var policy = (await boss.GetFromJsonAsync<List<PolicyDto>>("/api/approval-policies"))!.Single(p => p.StoreId == store);

        // 判斷在建單時就固定下來：老闆事後改規則，不會讓已送出的單據結果改變，稽核時查得到依據
        var tightened = await boss.PutAsJsonAsync($"/api/approval-policies/{policy.Id}",
            new { maxOrderAmount = 1000m, overReceiptTolerancePercent = 0m, rowVersion = policy.RowVersion });
        Assert.Equal(HttpStatusCode.OK, tightened.StatusCode);   // 確認規則真的改成更嚴格了，下面的斷言才有意義
        var approve = await manager.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/approve", new { rowVersion = order.RowVersion });

        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
    }

    [Fact]
    public async Task 修改叫貨單時重新判斷_改到超過上限就需要老闆核准()
    {
        var (_, managerName, ingredient) = await SetUpStoreAsync(Default([], maxOrder: 5000));
        var manager = await api.CreateClientAsAsync(managerName);
        var order = await CreateOrderAsync(manager, ingredient, 3000);

        var updated = await (await manager.PutAsJsonAsync($"/api/purchase-orders/{order.Id}",
                new { lines = new[] { new { ingredientId = ingredient, quantity = 8000m } }, rowVersion = order.RowVersion }))
            .Content.ReadFromJsonAsync<OrderDto>();

        Assert.Equal(("Manager", "Owner"), (order.ApprovalLevel, updated!.ApprovalLevel));
    }

    [Fact]
    public async Task 員工看得到核准層級_但看不到含金額的核准理由()
    {
        var (store, managerName, ingredient) = await SetUpStoreAsync(Default([], maxOrder: 5000));
        var manager = await api.CreateClientAsAsync(managerName);
        var order = await CreateOrderAsync(manager, ingredient, 6000);
        var staff = await CreateStaffClientAsync(store);

        var viewed = await staff.GetFromJsonAsync<OrderDto>($"/api/purchase-orders/{order.Id}");

        Assert.Equal("Owner", viewed!.ApprovalLevel);
        Assert.Null(viewed.ApprovalReason);   // 理由含金額與上限，屬於財務資訊
    }

    // ==================== 系統設定：讓單店的小餐廳也能直接使用 ====================

    [Fact]
    public async Task 預設老闆可以建立叫貨單_必須指定門市_建立後直接核准()
    {
        var (store, _, ingredient) = await SetUpStoreAsync(policy: null);
        var boss = await api.CreateClientAsAsync("boss");

        var withoutStore = await boss.PostAsJsonAsync("/api/purchase-orders",
            new { lines = new[] { new { ingredientId = ingredient, quantity = 100m } } });
        var withStore = await boss.PostAsJsonAsync("/api/purchase-orders",
            new { storeId = store, lines = new[] { new { ingredientId = ingredient, quantity = 100m } } });

        // 老闆本身就是核准者：建立後直接核准，等於直接向供應商下單
        Assert.Equal(HttpStatusCode.BadRequest, withoutStore.StatusCode);
        Assert.Equal(HttpStatusCode.Created, withStore.StatusCode);
        var order = await withStore.Content.ReadFromJsonAsync<OrderDto>();
        Assert.Equal(("Approved", "Owner", "boss"), (order!.Status, order.ApprovalLevel, order.Approved!.Username));
    }

    [Fact]
    public async Task 大型連鎖關閉設定後_老闆不能建單_只有老闆能修改設定()
    {
        var (store, managerName, ingredient) = await SetUpStoreAsync(policy: null);
        var boss = await api.CreateClientAsAsync("boss");
        var manager = await api.CreateClientAsAsync(managerName);

        var managerChange = await manager.PutAsJsonAsync("/api/settings", new { ownerCanCreatePurchaseOrders = false });
        var missingSetting = await boss.PutAsJsonAsync("/api/settings", new { });   // 漏送設定值，不能被當成 false 而悄悄關閉
        Assert.Equal(HttpStatusCode.BadRequest, missingSetting.StatusCode);
        var managerView = await manager.GetFromJsonAsync<SettingsDto>("/api/settings");   // 前端依設定決定是否顯示按鈕
        Assert.Equal(HttpStatusCode.Forbidden, managerChange.StatusCode);
        Assert.True(managerView!.OwnerCanCreatePurchaseOrders);

        try
        {
            var turnOff = await boss.PutAsJsonAsync("/api/settings", new { ownerCanCreatePurchaseOrders = false });
            var create = await boss.PostAsJsonAsync("/api/purchase-orders",
                new { storeId = store, lines = new[] { new { ingredientId = ingredient, quantity = 100m } } });
            // 沒帶門市也要直接告訴老闆「不能建單」，而不是先要求補上門市、補了之後才說不行
            var createWithoutStore = await boss.PostAsJsonAsync("/api/purchase-orders",
                new { lines = new[] { new { ingredientId = ingredient, quantity = 100m } } });
            // 修改不存在的單：仍是 404，不能讓前端誤以為單據存在、只是沒有權限
            var updateMissing = await boss.PutAsJsonAsync("/api/purchase-orders/999999",
                new { lines = new[] { new { ingredientId = ingredient, quantity = 100m } }, rowVersion = "AAAAAAAAAAA=" });

            Assert.Equal(HttpStatusCode.OK, turnOff.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, createWithoutStore.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, updateMissing.StatusCode);
        }
        finally
        {
            // 系統設定是全系統共用的：一定要改回預設，避免影響其他測試
            await boss.PutAsJsonAsync("/api/settings", new { ownerCanCreatePurchaseOrders = true });
        }
    }

    [Fact]
    public async Task 系統設定的資料遺失時_採用預設值_不會變成500_儲存時會補建()
    {
        var (store, _, ingredient) = await SetUpStoreAsync(policy: null);
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            // 例如維運清理資料時誤刪了設定那一筆
            await using (var ctx = db.CreateContext())
                await ctx.SystemSettings.ExecuteDeleteAsync();

            var settings = await boss.GetFromJsonAsync<SettingsDto>("/api/settings");
            var create = await boss.PostAsJsonAsync("/api/purchase-orders",
                new { storeId = store, lines = new[] { new { ingredientId = ingredient, quantity = 100m } } });
            var save = await boss.PutAsJsonAsync("/api/settings", new { ownerCanCreatePurchaseOrders = true });

            Assert.True(settings!.OwnerCanCreatePurchaseOrders);   // 預設值：小餐廳不用設定就能用
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            Assert.Equal(HttpStatusCode.OK, save.StatusCode);
            await using var check = db.CreateContext();
            Assert.Equal(1, await check.SystemSettings.CountAsync());   // 儲存時補建回來
        }
        finally
        {
            // 確保設定那一筆存在且為預設值，不影響其他測試
            await using var ctx = db.CreateContext();
            if (!await ctx.SystemSettings.AnyAsync())
            {
                ctx.SystemSettings.Add(new Models.SystemSetting { Id = Models.SystemSetting.SingletonId, OwnerCanCreatePurchaseOrders = true });
                await ctx.Database.OpenConnectionAsync();
                await ctx.Database.ExecuteSqlRawAsync("SET IDENTITY_INSERT SystemSettings ON");
                await ctx.SaveChangesAsync();
                await ctx.Database.ExecuteSqlRawAsync("SET IDENTITY_INSERT SystemSettings OFF");
            }
        }
    }

    // ---------- 測試輔助 ----------

    private record PolicyBody(List<int> StoreIds, decimal MaxOrderAmount, decimal? MaxWeeklyAmount = null,
        decimal OverReceiptTolerancePercent = 0, string? StartDate = null, string? EndDate = null, string? Name = null);
    private record PolicyDto(int Id, int StoreId, string? Name, decimal MaxOrderAmount, decimal? MaxWeeklyAmount,
        decimal OverReceiptTolerancePercent, string? StartDate, string? EndDate, string RowVersion);
    private record StampDto(int UserId, string Username, DateTime At);
    private record OrderDto(int Id, string Status, string ApprovalLevel, string? ApprovalReason, StampDto? Approved, string RowVersion);
    private record SettingsDto(bool OwnerCanCreatePurchaseOrders);
    private record IdDto(int Id);

    /// <summary>台灣今天的日期加減天數（規則的期間以台灣日期計算）</summary>
    private static string Today(int addDays = 0) =>
        TaipeiCalendar.ToTaipeiDate(DateTime.UtcNow).AddDays(addDays).ToString("yyyy-MM-dd");

    private static PolicyBody Default(List<int> storeIds, decimal maxOrder) => new(storeIds, maxOrder);

    private static PolicyBody Campaign(List<int> storeIds, int from, int to, decimal maxOrder, string? name = null) =>
        new(storeIds, maxOrder, StartDate: Today(from), EndDate: Today(to), Name: name);

    /// <summary>刪除規則；版本號以 HTTP 標準的 If-Match 標頭帶入（rowVersion 為 null 時不帶）</summary>
    private static Task<HttpResponseMessage> DeletePolicyAsync(HttpClient boss, int policyId, string? rowVersion)
    {
        var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/approval-policies/{policyId}");
        if (rowVersion is not null)
            request.Headers.IfMatch.Add(new System.Net.Http.Headers.EntityTagHeaderValue($"\"{rowVersion}\""));
        return boss.SendAsync(request);
    }

    private static async Task<PolicyDto> CreatePolicyAsync(HttpClient boss, PolicyBody body)
    {
        var response = await boss.PostAsJsonAsync("/api/approval-policies", body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<PolicyDto>>())!.Single();
    }

    /// <summary>
    /// 建立測試門市、店長、一個單價每公克 1 元的食材（叫貨數量＝金額），並依需要建立規則
    /// </summary>
    private async Task<(int StoreId, string ManagerUsername, int IngredientId)> SetUpStoreAsync(PolicyBody? policy)
    {
        var (store, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var boss = await api.CreateClientAsAsync("boss");
        var ingredient = await (await boss.PostAsJsonAsync("/api/ingredients", new
        {
            name = $"牛肉-{Guid.NewGuid():N}"[..20], unit = "g", stock = 0m, safetyStock = 0m, minOrderQty = 0m,
            unitCost = 1m, storeId = store,
        })).Content.ReadFromJsonAsync<IdDto>();
        if (policy is not null)
            await CreatePolicyAsync(boss, policy with { StoreIds = [store] });
        return (store, managerName, ingredient!.Id);
    }

    private static async Task<OrderDto> CreateOrderAsync(HttpClient manager, int ingredientId, decimal quantity)
    {
        var response = await manager.PostAsJsonAsync("/api/purchase-orders",
            new { lines = new[] { new { ingredientId, quantity } } });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OrderDto>())!;
    }

    /// <summary>在測試門市建立一個員工帳號並登入</summary>
    private async Task<HttpClient> CreateStaffClientAsync(int storeId)
    {
        await using var ctx = db.CreateContext();
        var staff = new Models.AppUser { Username = $"staff-{Guid.NewGuid():N}"[..20], Role = Auth.Roles.Staff, StoreId = storeId };
        staff.PasswordHash = new Microsoft.AspNetCore.Identity.PasswordHasher<Models.AppUser>()
            .HashPassword(staff, ApiFactory.DemoPassword);
        ctx.Users.Add(staff);
        await ctx.SaveChangesAsync();
        return await api.CreateClientAsAsync(staff.Username);
    }
}
