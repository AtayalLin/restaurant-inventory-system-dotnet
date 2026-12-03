using System.Text.Json;
using Microsoft.Playwright;

namespace InventoryApi.E2E;

/// <summary>
/// 端對端測試：用 Playwright 呼叫真正啟動的 API，依照實際的使用情境把業務流程走完。
/// </summary>
/// <remarks>
/// 每個測試是一個完整的情境，而不是單一規則（單一規則由 tests/InventoryApi.Tests 的整合測試逐條驗證）。
/// 種子資料：高雄總店(1) 高麗菜(1) 單價 0.05/g；左營店(2) 雞蛋(101) 單價 6/顆。
/// 帳號（密碼皆 Demo@1234）：boss＝老闆、manager1＝總店店長、staff1＝總店員工、manager2＝左營店店長。
/// 只有「連鎖門市的核准流程」會在左營店設定核准規則；總店一律沒有規則，其他情境不受影響。
/// </remarks>
[Collection(E2ECollection.Name)]
public class BusinessFlowTests(ApiServerFixture server)
{
    private const int HeadStore = 1, BranchStore = 2;
    private const int Cabbage = 1, Egg = 101;

    [Fact]
    public async Task 未登入呼叫API_回傳401_且為ProblemDetails格式()
    {
        await using var anonymous = await server.AnonymousAsync();

        var response = await anonymous.GetAsync("/api/purchase-orders");

        Assert.Equal(401, response.Status);
        Assert.StartsWith("application/problem+json", response.Headers["content-type"]);
    }

    [Fact]
    public async Task 單店小餐廳_老闆直接向供應商叫貨_建立後直接核准()
    {
        // 系統設定「老闆可以建叫貨單」預設開啟：小餐廳不用設定任何規則就能使用
        await using var boss = await server.LoginAsAsync("boss");

        var created = await boss.PostAsync("/api/purchase-orders", Json(new
        {
            storeId = HeadStore,
            note = "E2E：老闆直接叫貨",
            lines = new[] { new { ingredientId = Cabbage, quantity = 3000 } },
        }));

        Assert.Equal(201, created.Status);
        var order = await created.JsonBodyAsync();
        Assert.Equal("Approved", order.GetProperty("status").GetString());
        Assert.Equal("boss", order.GetProperty("approved").GetProperty("username").GetString());
        Assert.Equal(150m, order.GetProperty("totalAmount").GetDecimal());   // 3000g × 0.05 元
        Assert.EndsWith("Z", order.GetProperty("created").GetProperty("at").GetString());   // 時間帶 UTC 標記
    }

    [Fact]
    public async Task 連鎖門市_老闆設定核准規則_店長在規則內自行核准_超過上限或拆單時轉給老闆()
    {
        await WeekBoundary.AvoidAsync();   // 拆單情境用到本週累計：避開台灣時間週一 00:00 的週界
        await using var boss = await server.LoginAsAsync("boss");
        await using var manager = await server.LoginAsAsync("manager2");

        // 1. 老闆設定左營店的規則：單張上限 1,000 元、每週累計上限 1,500 元
        var policy = await boss.PostAsync("/api/approval-policies", Json(new
        {
            storeIds = new[] { BranchStore }, name = "E2E 平常規則", maxOrderAmount = 1000, maxWeeklyAmount = 1500,
        }));
        Assert.Equal(201, policy.Status);

        // 2. 店長叫 100 顆雞蛋（600 元）：規則內，自己核准
        var small = await CreateOrderAsync(manager, Egg, 100);
        Assert.Equal("Manager", small.GetProperty("approvalLevel").GetString());
        Assert.Equal(200, (await ApproveAsync(manager, small)).Status);

        // 3. 叫 200 顆（1,200 元）：超過單張上限，店長核准回 403，老闆核准成功
        var large = await CreateOrderAsync(manager, Egg, 200);
        Assert.Equal("Owner", large.GetProperty("approvalLevel").GetString());
        Assert.Equal(403, (await ApproveAsync(manager, large)).Status);
        Assert.Equal(200, (await ApproveAsync(boss, large)).Status);

        // 4. 拆單：再叫 150 顆（900 元）本週累計 1,500 元，剛好在上限內；再叫 50 顆（300 元）就超過了
        var withinWeekly = await CreateOrderAsync(manager, Egg, 150);
        var overWeekly = await CreateOrderAsync(manager, Egg, 50);
        Assert.Equal("Manager", withinWeekly.GetProperty("approvalLevel").GetString());
        Assert.Equal("Owner", overWeekly.GetProperty("approvalLevel").GetString());
        Assert.Contains("每週上限", overWeekly.GetProperty("approvalReason").GetString());
    }

    [Fact]
    public async Task 庫存標準量_店長設定尾牙備貨_看建議叫貨量_叫太多只提醒_老闆查得到修改紀錄()
    {
        await using var boss = await server.LoginAsAsync("boss");
        await using var manager = await server.LoginAsAsync("manager1");

        // 1. 店長新增一項食材：現有 1,000g、安全庫存 500g、平常的最大庫存量 3,000g
        //    （用新的食材，不影響其他情境使用的高麗菜）
        var ingredient = await (await manager.PostAsync("/api/ingredients", Json(new
        {
            name = $"E2E蘿蔔-{Guid.NewGuid():N}"[..20], unit = "g", stock = 1000, safetyStock = 500, maxStockQty = 3000,
        }))).JsonBodyAsync();
        var ingredientId = ingredient.GetProperty("id").GetInt32();
        Assert.Equal(2000m, ingredient.GetProperty("suggestedOrderQty").GetDecimal());   // 3000 − 1000

        // 2. 尾牙期間要多備貨：建立庫存活動，今天起 30 天，安全庫存 2,000g、最大庫存量 8,000g
        var today = InventoryApi.Services.TaipeiCalendar.ToTaipeiDate(DateTime.UtcNow);   // 活動期間以台灣日期計算
        var campaign = await manager.PostAsync("/api/stock-level-campaigns", Json(new
        {
            name = "E2E 尾牙", startDate = today.ToString("yyyy-MM-dd"), endDate = today.AddDays(30).ToString("yyyy-MM-dd"),
            items = new[] { new { ingredientId, safetyStock = 2000, maxStockQty = 8000 } },
        }));
        Assert.Equal(201, campaign.Status);

        // 3. 活動期間套用活動的標準量：低於安全庫存，建議叫 7,000g
        var during = await (await manager.GetAsync($"/api/ingredients/{ingredientId}")).JsonBodyAsync();
        Assert.Equal("E2E 尾牙", during.GetProperty("stockLevel").GetProperty("campaignName").GetString());
        Assert.True(during.GetProperty("belowSafetyStock").GetBoolean());
        Assert.Equal(7000m, during.GetProperty("suggestedOrderQty").GetDecimal());

        // 4. 店長叫了 7,500g：超過最大庫存量，照樣建立，只附上提醒
        var order = await CreateOrderAsync(manager, ingredientId, 7500);
        Assert.Contains(order.GetProperty("warnings").EnumerateArray(), w => w.GetString()!.Contains("超過最大庫存量"));

        // 5. 叫了之後，待核准的量算進去，建議叫貨量變成 0（不會重複叫貨）
        var after = await (await manager.GetAsync($"/api/ingredients/{ingredientId}")).JsonBodyAsync();
        Assert.Equal(7500m, after.GetProperty("pendingQty").GetDecimal());
        Assert.Equal(0m, after.GetProperty("suggestedOrderQty").GetDecimal());

        // 6. 老闆查得到誰在什麼時候設定了活動
        var history = await (await boss.GetAsync($"/api/stock-level-history?ingredientId={ingredientId}")).JsonBodyAsync();
        var entry = history.EnumerateArray().First();   // 新的在前；最早的一筆是新增食材時設定的初始值
        Assert.Equal("CampaignCreated", entry.GetProperty("action").GetString());
        Assert.Equal("manager1", entry.GetProperty("changedBy").GetProperty("username").GetString());
    }

    [Fact]
    public async Task 收貨入庫_員工分批收貨並拒收爛掉的部分_店長確認供應商不補後結案()
    {
        await using var boss = await server.LoginAsAsync("boss");
        await using var manager = await server.LoginAsAsync("manager1");
        await using var staff = await server.LoginAsAsync("staff1");

        // 1. 店長新增食材（用新的食材，不影響其他情境）並叫貨 1,000g，老闆核准（總店沒有核准規則）
        var ingredient = await (await manager.PostAsync("/api/ingredients", Json(new
        {
            name = $"E2E洋蔥-{Guid.NewGuid():N}"[..20], unit = "g", stock = 0, safetyStock = 0,
        }))).JsonBodyAsync();
        var ingredientId = ingredient.GetProperty("id").GetInt32();
        var order = await CreateOrderAsync(manager, ingredientId, 1000);
        var approved = await (await ApproveAsync(boss, order)).JsonBodyAsync();

        // 2. 員工收貨：到了 700g，其中 100g 爛掉拒收 → 入庫 600g，狀態變成部分到貨
        var receipt = await staff.PostAsync($"/api/purchase-orders/{order.GetProperty("id").GetInt32()}/receipts", Json(new
        {
            rowVersion = approved.GetProperty("rowVersion").GetString(),
            lines = new[] { new { ingredientId, acceptedQty = 600, rejectedQty = 100, rejectReason = "外層爛掉" } },
        }));
        Assert.Equal(201, receipt.Status);
        var receiptBody = await receipt.JsonBodyAsync();
        Assert.Equal("PartiallyReceived", receiptBody.GetProperty("purchaseOrderStatus").GetString());
        Assert.False(receiptBody.GetProperty("receivedByOrderer").GetBoolean());   // 下單與收貨由不同人負責

        // 3. 庫存加了 600g；還有 400g 在途（拒收的 100g 供應商可以補送）
        var afterReceipt = await (await manager.GetAsync($"/api/ingredients/{ingredientId}")).JsonBodyAsync();
        Assert.Equal(600m, afterReceipt.GetProperty("stock").GetDecimal());
        Assert.Equal(400m, afterReceipt.GetProperty("inTransitQty").GetDecimal());

        // 4. 供應商說剩下的不補了：店長結案，未到的量不再算在途
        var closed = await manager.PostAsync($"/api/purchase-orders/{order.GetProperty("id").GetInt32()}/close",
            Json(new { reason = "供應商缺貨，剩下的不補" }));
        Assert.Equal(200, closed.Status);
        Assert.Equal("Closed", (await closed.JsonBodyAsync()).GetProperty("status").GetString());
        var afterClose = await (await manager.GetAsync($"/api/ingredients/{ingredientId}")).JsonBodyAsync();
        Assert.Equal(0m, afterClose.GetProperty("inTransitQty").GetDecimal());
    }

    [Fact]
    public async Task 營運報表_出餐後店長看商品銷售排行與成本率_員工只看得到低庫存清單()
    {
        await using var manager = await server.LoginAsAsync("manager1");
        await using var staff = await server.LoginAsAsync("staff1");
        await using var boss = await server.LoginAsAsync("boss");

        // 1. 準備：老闆設定食材單價（每公克 0.1 元），店長建立店限定商品「E2E 炒麵」（售價 80、麵 300g＝成本 30）
        var noodle = await (await boss.PostAsync("/api/ingredients", Json(new
        {
            name = $"E2E麵-{Guid.NewGuid():N}"[..20], unit = "g", stock = 1000, safetyStock = 500, maxStockQty = 3000,
            unitCost = 0.1, storeId = HeadStore,
        }))).JsonBodyAsync();
        var noodleId = noodle.GetProperty("id").GetInt32();
        var product = await (await manager.PostAsync("/api/products", Json(new
        {
            name = $"E2E炒麵-{Guid.NewGuid():N}"[..20], price = 80,
            recipe = new[] { new { ingredientId = noodleId, quantity = 300 } },
        }))).JsonBodyAsync();
        var productId = product.GetProperty("id").GetInt32();

        // 2. 出餐 3 份：麵用掉 900g，剩 100g，低於安全庫存 500g。
        //    出餐前後各取一次台灣日期：剛好跨過午夜時，查詢期間仍包含這筆出餐
        var before = InventoryApi.Services.TaipeiCalendar.ToTaipeiDate(DateTime.UtcNow).ToString("yyyy-MM-dd");
        Assert.Equal(200, (await manager.PostAsync($"/api/products/{productId}/serve", Json(new { quantity = 3 }))).Status);
        var today = InventoryApi.Services.TaipeiCalendar.ToTaipeiDate(DateTime.UtcNow).ToString("yyyy-MM-dd");

        // 3. 店長看商品銷售排行：3 份、營業額 240、食材成本 90、成本率 37.5%
        var sales = await (await manager.GetAsync($"/api/reports/product-sales?from={before}&to={today}")).JsonBodyAsync();
        var row = sales.EnumerateArray().Single(r => r.GetProperty("productId").GetInt32() == productId);
        Assert.Equal((3, 240m, 90m, 37.5m), (row.GetProperty("servings").GetInt32(), row.GetProperty("sales").GetDecimal(),
            row.GetProperty("foodCost").GetDecimal(), row.GetProperty("foodCostPercent").GetDecimal()));

        // 4. 員工看不到營業額與成本，但看得到低庫存清單（建議叫貨量＝3000 − 100＝2900）
        Assert.Equal(403, (await staff.GetAsync($"/api/reports/daily-summary?from={today}&to={today}")).Status);
        var lowStock = await (await staff.GetAsync("/api/reports/low-stock")).JsonBodyAsync();
        var noodleRow = lowStock.EnumerateArray().Single(r => r.GetProperty("ingredientId").GetInt32() == noodleId);
        Assert.Equal(2900m, noodleRow.GetProperty("suggestedOrderQty").GetDecimal());
    }

    [Fact]
    public async Task 連鎖總部報表_老闆比較各門市並查看庫存價值_店長只看得到自己門市()
    {
        await using var boss = await server.LoginAsAsync("boss");
        await using var manager = await server.LoginAsAsync("manager2");   // 左營店
        var today = InventoryApi.Services.TaipeiCalendar.ToTaipeiDate(DateTime.UtcNow);
        var period = $"from={today.AddDays(-30):yyyy-MM-dd}&to={today:yyyy-MM-dd}";

        // 1. 老闆的門市比較：每家店一列（種子資料有總店與左營店）
        var comparison = await (await boss.GetAsync($"/api/reports/store-comparison?{period}")).JsonBodyAsync();
        var storeIds = comparison.EnumerateArray().Select(r => r.GetProperty("storeId").GetInt32()).ToList();
        Assert.Contains(HeadStore, storeIds);
        Assert.Contains(BranchStore, storeIds);

        // 2. 左營店的庫存價值：雞蛋那一列＝目前庫存 × 單價 6 元。合計用精確值加總後才四捨五入，
        //    和「各項四捨五入後再相加」最多差 0.005 × 項數（會計的標準做法：合計不累積四捨五入的誤差）
        var egg = await (await boss.GetAsync($"/api/ingredients/{Egg}")).JsonBodyAsync();
        var valuation = await (await boss.GetAsync($"/api/reports/inventory-valuation?storeId={BranchStore}")).JsonBodyAsync();
        var items = valuation.GetProperty("items").EnumerateArray().ToList();
        var eggRow = items.Single(i => i.GetProperty("ingredientId").GetInt32() == Egg);
        Assert.Equal(egg.GetProperty("stock").GetDecimal() * 6m, eggRow.GetProperty("value").GetDecimal());
        var difference = Math.Abs(items.Sum(i => i.GetProperty("value").GetDecimal()) - valuation.GetProperty("totalValue").GetDecimal());
        Assert.True(difference <= 0.005m * items.Count + 0.005m);

        // 3. 店長看門市比較：只有自己門市一列
        var managerView = await (await manager.GetAsync($"/api/reports/store-comparison?{period}")).JsonBodyAsync();
        Assert.Equal([BranchStore], managerView.EnumerateArray().Select(r => r.GetProperty("storeId").GetInt32()));
    }

    [Fact]
    public async Task 商品與出餐_總部建立商品_店長出餐_有出餐紀錄不能刪除_下架後不能出餐()
    {
        await using var boss = await server.LoginAsAsync("boss");
        await using var manager = await server.LoginAsAsync("manager1");

        // 1. 總部替總店建立商品（配方：高麗菜 10g）
        var product = await (await boss.PostAsync("/api/products", Json(new
        {
            name = $"E2E 高麗菜湯-{Guid.NewGuid():N}"[..20], price = 40, storeId = HeadStore,
            recipe = new[] { new { ingredientId = Cabbage, quantity = 10 } },
        }))).JsonBodyAsync();
        var productId = product.GetProperty("id").GetInt32();

        // 2. 店長出餐成功
        Assert.Equal(200, (await manager.PostAsync($"/api/products/{productId}/serve", Json(new { quantity = 1 }))).Status);

        // 3. 已有出餐紀錄：不能刪除，只能下架（報表才不會斷掉）
        Assert.Equal(409, (await boss.DeleteAsync($"/api/products/{productId}")).Status);

        // 4. 店長下架後，就不能再出餐
        Assert.Equal(200, (await manager.PatchAsync($"/api/products/{productId}/store-settings", Json(new { isActive = false }))).Status);
        Assert.Equal(404, (await manager.PostAsync($"/api/products/{productId}/serve", Json(new { quantity = 1 }))).Status);
    }

    [Fact]
    public async Task 員工可以查看叫貨單_但看不到金額與核准理由()
    {
        await using var manager = await server.LoginAsAsync("manager1");
        await using var staff = await server.LoginAsAsync("staff1");
        var order = await CreateOrderAsync(manager, Cabbage, 3000);

        var viewed = await (await staff.GetAsync($"/api/purchase-orders/{order.GetProperty("id").GetInt32()}")).JsonBodyAsync();

        // 員工現場驗收需要知道叫了什麼；單價、金額、含金額的核准理由屬於財務資訊
        Assert.Equal(3000m, viewed.GetProperty("lines")[0].GetProperty("orderedQty").GetDecimal());
        Assert.Equal(JsonValueKind.Null, viewed.GetProperty("totalAmount").ValueKind);
        Assert.Equal(JsonValueKind.Null, viewed.GetProperty("approvalReason").ValueKind);
    }

    // ---------- 測試輔助 ----------

    private static APIRequestContextOptions Json(object body) => new() { DataObject = body };

    /// <summary>店長建立叫貨單，確認建立成功並回傳內容</summary>
    private static async Task<JsonElement> CreateOrderAsync(IAPIRequestContext manager, int ingredientId, decimal quantity)
    {
        var response = await manager.PostAsync("/api/purchase-orders",
            Json(new { lines = new[] { new { ingredientId, quantity } } }));
        Assert.Equal(201, response.Status);
        return await response.JsonBodyAsync();
    }

    private static Task<IAPIResponse> ApproveAsync(IAPIRequestContext user, JsonElement order) =>
        user.PostAsync($"/api/purchase-orders/{order.GetProperty("id").GetInt32()}/approve",
            Json(new { rowVersion = order.GetProperty("rowVersion").GetString() }));
}
