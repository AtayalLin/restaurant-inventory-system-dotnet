using System.Net;
using System.Net.Http.Json;
using InventoryApi.Models;
using InventoryApi.Services;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Tests;

/// <summary>
/// 庫存標準量的整合測試（PR 2-3b），透過真實 HTTP 請求驗證。
///
/// 規則摘要（設計文件 3.6）：
/// - 安全庫存與最大庫存量由門市（店長）維護；最大庫存量 0＝未設定
/// - 建議叫貨量＝最大庫存量 − 現有庫存 − 未到貨數量（待核准＋已核准在途），兩者分開顯示
/// - 庫存活動：一個活動包含多項食材，期間內套用活動的安全庫存與最大庫存量，到期自動回到平常值；
///   同一項食材的活動期間不可重疊
/// - 每次修改都留紀錄（誰、什麼時候、從多少改成多少）
/// - 叫貨後超過最大庫存量：只提醒，不阻擋；不影響核准（核准只看金額）
///
/// 每個測試都在自己的測試門市進行（TestStores），不影響其他測試。
/// </summary>
[Collection(DatabaseCollection.Name)]
public class StockLevelTests(DatabaseFixture db, ApiFactory api)
{
    // ==================== 平常的最大庫存量與建議叫貨量 ====================

    [Fact]
    public async Task 店長設定最大庫存量_食材回應包含建議叫貨量()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);

        var created = await CreateIngredientAsync(manager, stock: 1000, safetyStock: 500, maxStockQty: 5000);

        Assert.Equal(5000m, created.MaxStockQty);
        Assert.Equal((500m, 5000m, null), (created.StockLevel.SafetyStock, created.StockLevel.MaxStockQty, created.StockLevel.CampaignName));
        Assert.Equal((0m, 0m), (created.PendingQty, created.InTransitQty));
        Assert.Equal(4000m, created.SuggestedOrderQty);   // 5000 − 1000
        Assert.False(created.BelowSafetyStock);
    }

    [Fact]
    public async Task 沒有設定最大庫存量時_沒有建議叫貨量()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);

        var created = await CreateIngredientAsync(manager, stock: 100, safetyStock: 500, maxStockQty: null);

        Assert.Equal(0m, created.MaxStockQty);
        Assert.Null(created.SuggestedOrderQty);
        Assert.True(created.BelowSafetyStock);   // 100 低於安全庫存 500
    }

    [Fact]
    public async Task 現有庫存已超過最大庫存量時_建議叫貨量為0()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);

        var created = await CreateIngredientAsync(manager, stock: 6000, safetyStock: 500, maxStockQty: 5000);

        Assert.Equal(0m, created.SuggestedOrderQty);
    }

    [Fact]
    public async Task 建議叫貨量扣除未結的叫貨單_待核准與已核准在途分開顯示()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);
        var boss = await api.CreateClientAsAsync("boss");
        var ingredient = await CreateIngredientAsync(manager, stock: 1000, safetyStock: 500, maxStockQty: 10000);

        await CreateOrderAsync(manager, ingredient.Id, 1000);                                   // 待核准
        var approved = await CreateOrderAsync(manager, ingredient.Id, 1500);
        await ApproveAsync(boss, approved);                                                      // 已核准
        var partial = await CreateOrderAsync(manager, ingredient.Id, 2000);
        await ApproveAsync(boss, partial);
        await SetPartiallyReceivedAsync(partial.Id, received: 500);                              // 部分到貨：還有 1500 沒到
        var cancelled = await CreateOrderAsync(manager, ingredient.Id, 9999);
        await manager.PostAsync($"/api/purchase-orders/{cancelled.Id}/cancel", null);           // 已取消：不算

        var result = await GetIngredientAsync(manager, ingredient.Id);

        Assert.Equal(1000m, result.PendingQty);
        Assert.Equal(3000m, result.InTransitQty);              // 1500 ＋（2000 − 500）
        Assert.Equal(5000m, result.SuggestedOrderQty);         // 10000 − 1000 − 1000 − 3000
    }

    [Fact]
    public async Task 最大庫存量不可小於安全庫存()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);
        var ingredient = await CreateIngredientAsync(manager, stock: 0, safetyStock: 500, maxStockQty: 1000);

        var create = await manager.PostAsJsonAsync("/api/ingredients",
            IngredientBody(stock: 0, safetyStock: 2000, maxStockQty: 1000));
        // 修改時只調高安全庫存、沒帶最大庫存量（保留原本的 1000）：同樣不合理
        var update = await manager.PutAsJsonAsync($"/api/ingredients/{ingredient.Id}",
            IngredientBody(stock: 0, safetyStock: 2000, maxStockQty: null, name: ingredient.Name, rowVersion: ingredient.RowVersion));

        Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, update.StatusCode);
        // 舊版前端沒有最大庫存量欄位：錯誤訊息要附上目前的數值，使用者才知道要找誰調整
        Assert.Contains("1000", await update.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task 修改食材時沒帶最大庫存量_保留原值()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);
        var ingredient = await CreateIngredientAsync(manager, stock: 0, safetyStock: 500, maxStockQty: 5000);

        // 舊版前端不認得這個欄位：沒帶時若被當成 0，最大庫存量會被悄悄清掉
        var response = await manager.PutAsJsonAsync($"/api/ingredients/{ingredient.Id}",
            IngredientBody(stock: 300, safetyStock: 500, maxStockQty: null, name: ingredient.Name, rowVersion: ingredient.RowVersion));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(5000m, (await response.Content.ReadFromJsonAsync<IngredientDto>())!.MaxStockQty);
    }

    // ==================== 庫存活動 ====================

    [Fact]
    public async Task 活動期間套用活動的安全庫存與最大庫存量_一個活動包含多項食材()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);
        var cabbage = await CreateIngredientAsync(manager, stock: 1000, safetyStock: 500, maxStockQty: 3000);
        var pork = await CreateIngredientAsync(manager, stock: 1000, safetyStock: 300, maxStockQty: 2000);

        var response = await manager.PostAsJsonAsync("/api/stock-level-campaigns", CampaignBody("尾牙", from: 0, to: 30,
            (cabbage.Id, 2000, 8000), (pork.Id, 1000, 5000)));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var c = await GetIngredientAsync(manager, cabbage.Id);
        var p = await GetIngredientAsync(manager, pork.Id);
        Assert.Equal((2000m, 8000m, "尾牙"), (c.StockLevel.SafetyStock, c.StockLevel.MaxStockQty, c.StockLevel.CampaignName));
        Assert.Equal((1000m, 5000m, "尾牙"), (p.StockLevel.SafetyStock, p.StockLevel.MaxStockQty, p.StockLevel.CampaignName));
        Assert.Equal(7000m, c.SuggestedOrderQty);   // 活動的 8000 − 1000
        Assert.True(c.BelowSafetyStock);    // 1000 低於活動的安全庫存 2000（平常的 500 則不會提醒）
        Assert.False(p.BelowSafetyStock);   // 1000 等於活動的安全庫存 1000，沒有低於
        Assert.Equal((500m, 3000m), (c.SafetyStock, c.MaxStockQty));            // 平常值不變，到期自動回復
    }

    [Fact]
    public async Task 活動還沒開始時_套用平常值()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);
        var cabbage = await CreateIngredientAsync(manager, stock: 1000, safetyStock: 500, maxStockQty: 3000);

        await CreateCampaignAsync(manager, CampaignBody("下個月的活動", from: 10, to: 20, (cabbage.Id, 2000, 8000)));

        var result = await GetIngredientAsync(manager, cabbage.Id);
        Assert.Equal((500m, 3000m, null), (result.StockLevel.SafetyStock, result.StockLevel.MaxStockQty, result.StockLevel.CampaignName));
    }

    [Fact]
    public async Task 同一項食材的活動期間重疊時_回409_不同食材不受影響()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);
        var cabbage = await CreateIngredientAsync(manager, stock: 0, safetyStock: 0, maxStockQty: 3000);
        var pork = await CreateIngredientAsync(manager, stock: 0, safetyStock: 0, maxStockQty: 3000);
        await CreateCampaignAsync(manager, CampaignBody("尾牙", from: 0, to: 30, (cabbage.Id, 0, 8000)));

        var overlapping = await manager.PostAsJsonAsync("/api/stock-level-campaigns",
            CampaignBody("年菜", from: 20, to: 40, (pork.Id, 0, 5000), (cabbage.Id, 0, 9000)));
        var otherIngredient = await manager.PostAsJsonAsync("/api/stock-level-campaigns",
            CampaignBody("年菜", from: 20, to: 40, (pork.Id, 0, 5000)));

        Assert.Equal(HttpStatusCode.Conflict, overlapping.StatusCode);
        Assert.Contains("尾牙", await overlapping.Content.ReadAsStringAsync());   // 告訴店長跟哪個活動重疊
        Assert.Equal(HttpStatusCode.Created, otherIngredient.StatusCode);
    }

    [Fact]
    public async Task 同時建立兩個重疊的活動_只有一個成功()
    {
        // 「檢查重疊 → 寫入」之間沒有排隊的話，兩個請求都檢查不到對方。
        // 門市鎖會讓第二個請求等第一個請求的交易結束，所以真的同時送出、重複 5 輪
        for (var round = 0; round < 5; round++)
        {
            var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
            var managerA = await api.CreateClientAsAsync(managerName);
            var managerB = await api.CreateClientAsAsync(managerName);
            var cabbage = await CreateIngredientAsync(managerA, stock: 0, safetyStock: 0, maxStockQty: 3000);

            var results = await Task.WhenAll(
                managerA.PostAsJsonAsync("/api/stock-level-campaigns", CampaignBody("A", from: 0, to: 30, (cabbage.Id, 0, 8000))),
                managerB.PostAsJsonAsync("/api/stock-level-campaigns", CampaignBody("B", from: 10, to: 40, (cabbage.Id, 0, 9000))));

            Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], results.Select(r => r.StatusCode).Order());
        }
    }

    [Fact]
    public async Task 活動內容不合理時_回400()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);
        var cabbage = await CreateIngredientAsync(manager, stock: 0, safetyStock: 0, maxStockQty: 0);

        var maxBelowSafety = CampaignBody("A", 0, 30, (cabbage.Id, 9000, 8000));
        var endBeforeStart = CampaignBody("A", 30, 0, (cabbage.Id, 0, 8000));
        var duplicated = CampaignBody("A", 0, 30, (cabbage.Id, 0, 8000), (cabbage.Id, 0, 9000));
        var noItems = CampaignBody("A", 0, 30);
        var zeroMax = CampaignBody("A", 0, 30, (cabbage.Id, 0, 0));

        foreach (var body in new[] { maxBelowSafety, endBeforeStart, duplicated, noItems, zeroMax })
        {
            var response = await manager.PostAsJsonAsync("/api/stock-level-campaigns", body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Fact]
    public async Task 活動只能使用自己門市的食材_也看不到他店的活動()
    {
        var (_, managerA) = await TestStores.CreateStoreWithManagerAsync(db);
        var (_, managerB) = await TestStores.CreateStoreWithManagerAsync(db);
        var a = await api.CreateClientAsAsync(managerA);
        var b = await api.CreateClientAsAsync(managerB);
        var cabbageA = await CreateIngredientAsync(a, stock: 0, safetyStock: 0, maxStockQty: 0);
        var campaignA = await CreateCampaignAsync(a, CampaignBody("A 店活動", 0, 30, (cabbageA.Id, 0, 8000)));

        var useOtherStoreIngredient = await b.PostAsJsonAsync("/api/stock-level-campaigns",
            CampaignBody("偷用", 0, 30, (cabbageA.Id, 0, 8000)));
        var readOther = await b.GetAsync($"/api/stock-level-campaigns/{campaignA.Id}");
        var listOther = await b.GetFromJsonAsync<List<CampaignDto>>("/api/stock-level-campaigns");

        Assert.Equal(HttpStatusCode.BadRequest, useOtherStoreIngredient.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, readOther.StatusCode);
        Assert.DoesNotContain(listOther!, c => c.Id == campaignA.Id);
    }

    [Fact]
    public async Task 老闆建立活動必須指定門市_員工不能管理活動()
    {
        var (storeId, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);
        var boss = await api.CreateClientAsAsync("boss");
        var staff = await api.CreateClientAsAsync("staff1");
        var cabbage = await CreateIngredientAsync(manager, stock: 0, safetyStock: 0, maxStockQty: 0);

        var withoutStore = await boss.PostAsJsonAsync("/api/stock-level-campaigns", CampaignBody("A", 0, 30, (cabbage.Id, 0, 8000)));
        var withStore = await boss.PostAsJsonAsync("/api/stock-level-campaigns",
            CampaignBody("A", 0, 30, (cabbage.Id, 0, 8000)) with { StoreId = storeId });
        var byStaff = await staff.GetAsync("/api/stock-level-campaigns");

        Assert.Equal(HttpStatusCode.BadRequest, withoutStore.StatusCode);
        Assert.Equal(HttpStatusCode.Created, withStore.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, byStaff.StatusCode);
    }

    [Fact]
    public async Task 修改活動需要版本號_用舊版本修改回409()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);
        var cabbage = await CreateIngredientAsync(manager, stock: 0, safetyStock: 0, maxStockQty: 0);
        var campaign = await CreateCampaignAsync(manager, CampaignBody("尾牙", 0, 30, (cabbage.Id, 0, 8000)));

        var first = await manager.PutAsJsonAsync($"/api/stock-level-campaigns/{campaign.Id}",
            CampaignBody("尾牙", 0, 30, (cabbage.Id, 0, 9000)) with { RowVersion = campaign.RowVersion });
        var stale = await manager.PutAsJsonAsync($"/api/stock-level-campaigns/{campaign.Id}",
            CampaignBody("尾牙", 0, 30, (cabbage.Id, 0, 1000)) with { RowVersion = campaign.RowVersion });
        var missing = await manager.PutAsJsonAsync($"/api/stock-level-campaigns/{campaign.Id}",
            CampaignBody("尾牙", 0, 30, (cabbage.Id, 0, 1000)));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal(9000m, (await GetIngredientAsync(manager, cabbage.Id)).StockLevel.MaxStockQty);
    }

    [Fact]
    public async Task 刪除活動需要IfMatch_刪除後回到平常值()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);
        var cabbage = await CreateIngredientAsync(manager, stock: 0, safetyStock: 0, maxStockQty: 3000);
        var campaign = await CreateCampaignAsync(manager, CampaignBody("尾牙", 0, 30, (cabbage.Id, 0, 8000)));

        var withoutIfMatch = await DeleteCampaignAsync(manager, campaign.Id, rowVersion: null);
        var deleted = await DeleteCampaignAsync(manager, campaign.Id, campaign.RowVersion);

        Assert.Equal((HttpStatusCode)428, withoutIfMatch.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(3000m, (await GetIngredientAsync(manager, cabbage.Id)).StockLevel.MaxStockQty);
    }

    [Fact]
    public async Task 食材已用於庫存活動時_不能刪除()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);
        var cabbage = await CreateIngredientAsync(manager, stock: 0, safetyStock: 0, maxStockQty: 0);
        await CreateCampaignAsync(manager, CampaignBody("尾牙", 0, 30, (cabbage.Id, 0, 8000)));

        var response = await manager.DeleteAsync($"/api/ingredients/{cabbage.Id}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("庫存活動", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task 活動列表預設只列出進行中與未來的活動_可以指定包含已結束的活動()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);
        var cabbage = await CreateIngredientAsync(manager, stock: 0, safetyStock: 0, maxStockQty: 0);
        var ended = await CreateCampaignAsync(manager, CampaignBody("去年尾牙", -30, -10, (cabbage.Id, 0, 8000)));
        var current = await CreateCampaignAsync(manager, CampaignBody("今年尾牙", 0, 30, (cabbage.Id, 0, 8000)));

        // 活動會一直累積：平常只需要看還有效的；查歷史時再指定 includeEnded，並有筆數上限
        var byDefault = await manager.GetFromJsonAsync<List<CampaignDto>>("/api/stock-level-campaigns");
        var withEnded = await manager.GetFromJsonAsync<List<CampaignDto>>("/api/stock-level-campaigns?includeEnded=true");
        var tooMany = await manager.GetAsync("/api/stock-level-campaigns?take=201");
        // 老闆可以指定門市：門市多的時候，不會被某一家店的活動佔滿筆數（另一家店的活動不會出現）
        var (_, otherManagerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var otherManager = await api.CreateClientAsAsync(otherManagerName);
        var otherCabbage = await CreateIngredientAsync(otherManager, stock: 0, safetyStock: 0, maxStockQty: 0);
        await CreateCampaignAsync(otherManager, CampaignBody("他店活動", 0, 30, (otherCabbage.Id, 0, 8000)));
        var boss = await api.CreateClientAsAsync("boss");
        var byStore = await boss.GetFromJsonAsync<List<CampaignDto>>(
            $"/api/stock-level-campaigns?storeId={current.StoreId}&includeEnded=true");

        Assert.Equal([current.Id], byDefault!.Select(c => c.Id));
        Assert.Equal([ended.Id, current.Id], withEnded!.Select(c => c.Id));
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Equal([ended.Id, current.Id], byStore!.Select(c => c.Id));
    }

    // ==================== 修改紀錄 ====================

    [Fact]
    public async Task 修改安全庫存或最大庫存量_留下修改紀錄_其他欄位的修改不留紀錄()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);
        var ingredient = await CreateIngredientAsync(manager, stock: 0, safetyStock: 500, maxStockQty: 3000);

        // 只改庫存（日常盤點）：不是標準量的修改，不留紀錄
        var stockOnly = await PutIngredientAsync(manager, ingredient, stock: 100, safetyStock: 500, maxStockQty: 3000);
        // 改標準量：留紀錄
        await PutIngredientAsync(manager, stockOnly, stock: 100, safetyStock: 800, maxStockQty: 4000);

        var history = (await manager.GetFromJsonAsync<List<HistoryDto>>($"/api/stock-level-history?ingredientId={ingredient.Id}"))!;

        // 新的在前：新增時設定的初始值也留紀錄（Old 為 null），只改庫存的那次不留
        Assert.Equal(["IngredientUpdated", "IngredientCreated"], history.Select(h => h.Action));
        Assert.Equal((null, 500m, null, 3000m),
            (history[1].OldSafetyStock, history[1].NewSafetyStock, history[1].OldMaxStockQty, history[1].NewMaxStockQty));
        var entry = history[0];
        Assert.Equal((500m, 800m, 3000m, 4000m), (entry.OldSafetyStock, entry.NewSafetyStock, entry.OldMaxStockQty, entry.NewMaxStockQty));
        Assert.Equal((ingredient.Name, managerName), (entry.IngredientName, entry.ChangedBy.Username));
    }

    [Fact]
    public async Task 活動的新增修改刪除都留下修改紀錄_員工看不到()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);
        var staff = await api.CreateClientAsAsync("staff1");
        var cabbage = await CreateIngredientAsync(manager, stock: 0, safetyStock: 0, maxStockQty: 0);
        var campaign = await CreateCampaignAsync(manager, CampaignBody("尾牙", 0, 30, (cabbage.Id, 1000, 8000)));
        var updated = await (await manager.PutAsJsonAsync($"/api/stock-level-campaigns/{campaign.Id}",
            CampaignBody("尾牙", 0, 30, (cabbage.Id, 1000, 9000)) with { RowVersion = campaign.RowVersion }))
            .Content.ReadFromJsonAsync<CampaignDto>();
        await DeleteCampaignAsync(manager, campaign.Id, updated!.RowVersion);

        var history = (await manager.GetFromJsonAsync<List<HistoryDto>>($"/api/stock-level-history?ingredientId={cabbage.Id}"))!
            .Where(h => h.Action.StartsWith("Campaign")).ToList();   // 排除新增食材的那一筆
        var byStaff = await staff.GetAsync($"/api/stock-level-history?ingredientId={cabbage.Id}");

        // 新的在前；刪除活動後仍保留活動名稱，查得到當時的設定
        Assert.Equal(["CampaignDeleted", "CampaignUpdated", "CampaignCreated"], history!.Select(h => h.Action));
        Assert.All(history!, h => Assert.Equal("尾牙", h.CampaignName));
        Assert.Equal((null, 8000m), (history![2].OldMaxStockQty, history[2].NewMaxStockQty));
        Assert.Equal((8000m, 9000m), (history[1].OldMaxStockQty, history[1].NewMaxStockQty));
        Assert.Equal((9000m, null), (history[0].OldMaxStockQty, history[0].NewMaxStockQty));
        Assert.Equal(HttpStatusCode.Forbidden, byStaff.StatusCode);
    }

    [Fact]
    public async Task 修改活動時移除的食材_紀錄保留移除前的活動期間()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);
        var cabbage = await CreateIngredientAsync(manager, stock: 0, safetyStock: 0, maxStockQty: 0);
        var pork = await CreateIngredientAsync(manager, stock: 0, safetyStock: 0, maxStockQty: 0);
        var campaign = await CreateCampaignAsync(manager, CampaignBody("尾牙", 0, 30, (cabbage.Id, 0, 8000), (pork.Id, 0, 5000)));

        // 同時改期間並移除豬肉：豬肉從來沒在新期間套用過，紀錄要寫「從原本期間的活動移除」
        var response = await manager.PutAsJsonAsync($"/api/stock-level-campaigns/{campaign.Id}",
            CampaignBody("年菜", 40, 50, (cabbage.Id, 0, 8000)) with { RowVersion = campaign.RowVersion });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var removed = (await manager.GetFromJsonAsync<List<HistoryDto>>($"/api/stock-level-history?ingredientId={pork.Id}"))![0];
        Assert.Equal(("CampaignUpdated", 5000m, (decimal?)null), (removed.Action, removed.OldMaxStockQty, removed.NewMaxStockQty));
        Assert.Equal(("尾牙", Today(0), Today(30)), (removed.CampaignName, removed.CampaignStartDate, removed.CampaignEndDate));
        // 留在活動裡的高麗菜：紀錄是新的名稱與期間（原本的期間在前一筆「新增活動」的紀錄裡）
        var kept = (await manager.GetFromJsonAsync<List<HistoryDto>>($"/api/stock-level-history?ingredientId={cabbage.Id}"))![0];
        Assert.Equal(("年菜", Today(40), Today(50)), (kept.CampaignName, kept.CampaignStartDate, kept.CampaignEndDate));
    }

    [Fact]
    public async Task 刪除活動的IfMatch必須是加上雙引號的版本號()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);
        var cabbage = await CreateIngredientAsync(manager, stock: 0, safetyStock: 0, maxStockQty: 0);
        var campaign = await CreateCampaignAsync(manager, CampaignBody("尾牙", 0, 30, (cabbage.Id, 0, 8000)));

        // 沒加雙引號、空的 ""：格式錯誤要回 400，而不是被當成「版本不符」回 409，前端才不會誤以為有人同時修改
        foreach (var value in new[] { campaign.RowVersion, "\"\"" })
        {
            var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/stock-level-campaigns/{campaign.Id}");
            request.Headers.TryAddWithoutValidation("If-Match", value);
            Assert.Equal(HttpStatusCode.BadRequest, (await manager.SendAsync(request)).StatusCode);
        }
    }

    [Fact]
    public async Task 超收的單不會抵掉其他單的在途數量()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);
        var boss = await api.CreateClientAsAsync("boss");
        var ingredient = await CreateIngredientAsync(manager, stock: 0, safetyStock: 0, maxStockQty: 10000);
        var over = await CreateOrderAsync(manager, ingredient.Id, 1000);
        await ApproveAsync(boss, over);
        await SetPartiallyReceivedAsync(over.Id, received: 1100);   // 超收 100（容差內允許超收，PR 2-4）
        var other = await CreateOrderAsync(manager, ingredient.Id, 500);
        await ApproveAsync(boss, other);

        var result = await GetIngredientAsync(manager, ingredient.Id);

        Assert.Equal(500m, result.InTransitQty);   // 超收的那張算 0，不是 −100
    }

    // ==================== 叫貨時的提醒 ====================

    [Fact]
    public async Task 叫貨後超過最大庫存量_只提醒不阻擋()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);
        var cabbage = await CreateIngredientAsync(manager, stock: 1000, safetyStock: 0, maxStockQty: 5000);
        await CreateOrderAsync(manager, cabbage.Id, 2000);   // 另一張未到貨的單

        var within = await manager.PostAsJsonAsync("/api/purchase-orders",
            new { lines = new[] { new { ingredientId = cabbage.Id, quantity = 2000m } } });   // 1000 ＋ 2000 ＋ 2000 = 5000，剛好
        var over = await manager.PostAsJsonAsync("/api/purchase-orders",
            new { lines = new[] { new { ingredientId = cabbage.Id, quantity = 500m } } });    // 5500

        Assert.Equal(HttpStatusCode.Created, within.StatusCode);
        Assert.Empty((await within.Content.ReadFromJsonAsync<OrderDto>())!.Warnings);
        Assert.Equal(HttpStatusCode.Created, over.StatusCode);
        var warning = Assert.Single((await over.Content.ReadFromJsonAsync<OrderDto>())!.Warnings);
        Assert.Contains("超過最大庫存量", warning);
        Assert.Contains("5500", warning);
    }

    [Fact]
    public async Task 修改叫貨單時_提醒不會重複計算這張單自己()
    {
        var (_, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var manager = await api.CreateClientAsAsync(managerName);
        var cabbage = await CreateIngredientAsync(manager, stock: 1000, safetyStock: 0, maxStockQty: 5000);
        var order = await CreateOrderAsync(manager, cabbage.Id, 3000);

        // 改成 4000：1000 ＋ 4000 = 5000，剛好不超過（若把修改前的 3000 也算進去，就會誤報）
        var response = await manager.PutAsJsonAsync($"/api/purchase-orders/{order.Id}",
            new { lines = new[] { new { ingredientId = cabbage.Id, quantity = 4000m } }, rowVersion = order.RowVersion });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty((await response.Content.ReadFromJsonAsync<OrderDto>())!.Warnings);
    }

    // ---------- 測試輔助 ----------

    private record StockLevelDto(decimal SafetyStock, decimal MaxStockQty, int? CampaignId, string? CampaignName);
    private record IngredientDto(int Id, string Name, decimal Stock, decimal SafetyStock, decimal MaxStockQty,
        StockLevelDto StockLevel, decimal PendingQty, decimal InTransitQty, decimal? SuggestedOrderQty, bool BelowSafetyStock,
        string RowVersion);
    private record CampaignItemBody(int IngredientId, decimal SafetyStock, decimal MaxStockQty);
    private record CampaignRequest(string Name, string StartDate, string EndDate, List<CampaignItemBody> Items,
        int? StoreId = null, string? RowVersion = null);
    private record CampaignDto(int Id, int StoreId, string Name, string StartDate, string EndDate, string RowVersion);
    private record StampDto(int UserId, string Username, DateTime At);
    private record HistoryDto(int Id, int? IngredientId, string IngredientName, int? CampaignId, string? CampaignName,
        string? CampaignStartDate, string? CampaignEndDate, string Action,
        decimal? OldSafetyStock, decimal? NewSafetyStock, decimal? OldMaxStockQty, decimal? NewMaxStockQty, StampDto ChangedBy);
    private record OrderDto(int Id, string Status, List<string> Warnings, string RowVersion);

    /// <summary>台灣今天的日期加減天數（活動期間以台灣日期計算）</summary>
    private static string Today(int addDays = 0) =>
        TaipeiCalendar.ToTaipeiDate(DateTime.UtcNow).AddDays(addDays).ToString("yyyy-MM-dd");

    private static CampaignRequest CampaignBody(string name, int from, int to,
        params (int IngredientId, decimal SafetyStock, decimal MaxStockQty)[] items) =>
        new(name, Today(from), Today(to), items.Select(i => new CampaignItemBody(i.IngredientId, i.SafetyStock, i.MaxStockQty)).ToList());

    private static object IngredientBody(decimal stock, decimal safetyStock, decimal? maxStockQty,
        string? name = null, string? rowVersion = null) => new
    {
        name = name ?? $"食材-{Guid.NewGuid():N}"[..20], unit = "g", stock, safetyStock, maxStockQty, rowVersion,
    };

    private static async Task<IngredientDto> CreateIngredientAsync(HttpClient client, decimal stock, decimal safetyStock, decimal? maxStockQty)
    {
        var response = await client.PostAsJsonAsync("/api/ingredients", IngredientBody(stock, safetyStock, maxStockQty));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<IngredientDto>())!;
    }

    private static async Task<IngredientDto> PutIngredientAsync(HttpClient client, IngredientDto current,
        decimal stock, decimal safetyStock, decimal maxStockQty)
    {
        var response = await client.PutAsJsonAsync($"/api/ingredients/{current.Id}",
            IngredientBody(stock, safetyStock, maxStockQty, current.Name, current.RowVersion));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<IngredientDto>())!;
    }

    private static async Task<IngredientDto> GetIngredientAsync(HttpClient client, int id) =>
        (await client.GetFromJsonAsync<IngredientDto>($"/api/ingredients/{id}"))!;

    private static async Task<CampaignDto> CreateCampaignAsync(HttpClient client, CampaignRequest body)
    {
        var response = await client.PostAsJsonAsync("/api/stock-level-campaigns", body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CampaignDto>())!;
    }

    /// <summary>刪除活動；版本號以 HTTP 標準的 If-Match 標頭帶入（rowVersion 為 null 時不帶）</summary>
    private static Task<HttpResponseMessage> DeleteCampaignAsync(HttpClient client, int id, string? rowVersion)
    {
        var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/stock-level-campaigns/{id}");
        if (rowVersion is not null)
            request.Headers.IfMatch.Add(new System.Net.Http.Headers.EntityTagHeaderValue($"\"{rowVersion}\""));
        return client.SendAsync(request);
    }

    private static async Task<OrderDto> CreateOrderAsync(HttpClient manager, int ingredientId, decimal quantity)
    {
        var response = await manager.PostAsJsonAsync("/api/purchase-orders",
            new { lines = new[] { new { ingredientId, quantity } } });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OrderDto>())!;
    }

    private static async Task ApproveAsync(HttpClient boss, OrderDto order)
    {
        var response = await boss.PostAsJsonAsync($"/api/purchase-orders/{order.Id}/approve", new { rowVersion = order.RowVersion });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>收貨 API 在 PR 2-4 才加入，這裡直接改資料庫，模擬「部分到貨」</summary>
    private async Task SetPartiallyReceivedAsync(int orderId, decimal received)
    {
        await using var ctx = db.CreateContext();
        var order = await ctx.PurchaseOrders.Include(o => o.Lines).SingleAsync(o => o.Id == orderId);
        order.Status = PurchaseOrderStatus.PartiallyReceived;
        order.Lines.Single().ReceivedQty = received;
        await ctx.SaveChangesAsync();
    }
}
