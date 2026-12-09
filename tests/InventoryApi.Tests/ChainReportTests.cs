using System.Net;
using System.Net.Http.Json;
using InventoryApi.Models;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Tests;

/// <summary>
/// 連鎖總部報表的整合測試（PR 2-5b），透過真實 HTTP 請求驗證。
///
/// 報表摘要（設計文件 3.8）：
/// - 門市比較：每家店一列（份數、營業額、食材成本率、進貨金額、庫存價值、拒收次數）
/// - 庫存價值：每項食材的庫存 × 單價，依價值排序，附合計
/// - 收貨稽核：拒收明細（原因、拒收金額）、下單與收貨為同一人的收貨單
/// - 拆單標記：同一門市同一食材，7 天內多張店長自行核准的單，合計超過單張上限（設計文件 3.2，不阻擋）
/// 四支都有金額：老闆與店長可以看（店長只看自己門市），員工不能看。
/// </summary>
[Collection(DatabaseCollection.Name)]
public class ChainReportTests(DatabaseFixture db, ApiFactory api)
{
    // ==================== 門市比較 ====================

    [Fact]
    public async Task 門市比較_每家店一列_店長只看得到自己門市()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        await AddServeAsync(a, quantity: 2);   // A 店：營業額 200、成本 60
        await AddServeAsync(b, quantity: 1);   // B 店：營業額 100、成本 30
        await AddReceiptAsync(a, acceptedQty: 500, rejectedQty: 100, reason: "壓傷");   // A 店進貨 500 × 0.1 = 50 元、拒收 1 次
        var boss = await api.CreateClientAsAsync("boss");

        var all = await GetAsync<List<StoreRowDto>>(boss, $"/api/reports/store-comparison?{Period}");
        var managerView = await GetAsync<List<StoreRowDto>>(a.Manager, $"/api/reports/store-comparison?{Period}");

        var rowA = all.Single(r => r.StoreId == a.StoreId);
        Assert.Equal((2, 200m, 60m, 30.0m, 50m, 1), (rowA.Servings, rowA.Sales, rowA.FoodCost, rowA.FoodCostPercent, rowA.PurchaseAmount, rowA.RejectedReceiptLines));
        Assert.Equal(1550m, rowA.InventoryValue);   // 目前的庫存價值：白飯（10000 ＋ 500）× 0.1 ＋ 蛋 100 × 5
        Assert.Contains(all, r => r.StoreId == b.StoreId);
        Assert.Equal([a.StoreId], managerView.Select(r => r.StoreId));   // 店長只看得到自己門市
    }

    // ==================== 庫存價值 ====================

    [Fact]
    public async Task 庫存價值_庫存乘單價_依價值排序_附合計()
    {
        var s = await SetUpAsync();   // 白飯 10000g × 0.1 ＝ 1000；蛋 100 顆 × 5 ＝ 500
        // 店長自己建的食材，總部還沒設定單價：價值算成 0，但要讓老闆知道合計沒有包含它
        var unpriced = await (await s.Manager.PostAsJsonAsync("/api/ingredients",
            new { name = $"自備醬料-{Guid.NewGuid():N}"[..20], unit = "g", stock = 3000m, safetyStock = 0m })).Content.ReadFromJsonAsync<IdDto>();

        var report = await GetAsync<InventoryValueDto>(s.Manager, "/api/reports/inventory-valuation");

        Assert.Equal([(s.RiceId, 1000m), (s.EggId, 500m), (unpriced!.Id, 0m)], report.Items.Select(i => (i.IngredientId, i.Value)));
        Assert.Equal((1500m, 1), (report.TotalValue, report.UnpricedItemCount));
    }

    // ==================== 收貨稽核 ====================

    [Fact]
    public async Task 收貨稽核_拒收明細與拒收金額_下單與收貨為同一人的收貨單()
    {
        var s = await SetUpAsync();
        await AddReceiptAsync(s, acceptedQty: 900, rejectedQty: 100, reason: "外層爛掉", receivedByOrderer: true);
        await AddReceiptAsync(s, acceptedQty: 1000, rejectedQty: 0, reason: null, receivedByOrderer: false);

        var report = await GetAsync<ReceiptAuditDto>(s.Manager, $"/api/reports/receipt-audit?{Period}");

        Assert.Equal((2, 1), (report.TotalReceipts, report.ReceiptsWithRejection));
        var rejected = Assert.Single(report.Rejections);
        Assert.Equal((100m, "外層爛掉", 10m), (rejected.RejectedQty, rejected.Reason, rejected.RejectedAmount));   // 100g × 叫貨單價 0.1
        Assert.Single(report.ReceivedByOrderer);
        Assert.False(report.RejectionsTruncated || report.ReceivedByOrdererTruncated);
    }

    // ==================== 拆單標記 ====================

    [Fact]
    public async Task 拆單標記_同一食材7天內多張店長自核的單_合計超過單張上限()
    {
        var s = await SetUpAsync(maxOrderAmount: 1000);
        // 白飯 6000g（600 元）兩張，隔 3 天：每張都在上限內，合計 1200 元超過單張上限 1000 元
        var first = await AddOrderAsync(s, s.RiceId, 6000, "2026-11-20T02:00:00Z", approvedByManager: true);
        var second = await AddOrderAsync(s, s.RiceId, 6000, "2026-11-23T02:00:00Z", approvedByManager: true);

        var flags = (await GetAsync<SplitFlagsDto>(s.Manager, $"/api/reports/split-order-flags?{Period}")).Flags;

        var flag = Assert.Single(flags);
        Assert.Equal((s.RiceId, 1200m, 1000m), (flag.IngredientId, flag.TotalAmount, flag.MaxOrderAmount));
        Assert.Equal([first, second], flag.Orders.Select(o => o.PurchaseOrderId));
    }

    [Fact]
    public async Task 拆單標記_不同食材_間隔超過7天_老闆核准的單_合計在上限內_都不標記()
    {
        // 篩選類的測試要先放入「應該被篩掉」的資料，單獨執行時才證明得了篩選有效
        var s = await SetUpAsync(maxOrderAmount: 1000);
        await AddOrderAsync(s, s.RiceId, 6000, "2026-11-01T02:00:00Z", approvedByManager: true);
        await AddOrderAsync(s, s.RiceId, 6000, "2026-11-08T02:00:00Z", approvedByManager: true);   // 隔 7 天整：不在同一個 7 天內
        await AddOrderAsync(s, s.EggId, 100, "2026-11-08T03:00:00Z", approvedByManager: true);     // 不同食材（500 元）
        await AddOrderAsync(s, s.RiceId, 6000, "2026-11-20T02:00:00Z", approvedByManager: false);  // 店長層級、但由老闆核准：不是自行核准
        await AddOrderAsync(s, s.RiceId, 6000, "2026-11-21T02:00:00Z", approvedByManager: true);
        await AddOrderAsync(s, s.EggId, 60, "2026-11-25T02:00:00Z", approvedByManager: true);      // 蛋 300 ＋ 300：合計 600 在上限內
        await AddOrderAsync(s, s.EggId, 60, "2026-11-26T02:00:00Z", approvedByManager: true);

        var report = await GetAsync<SplitFlagsDto>(s.Manager, $"/api/reports/split-order-flags?{Period}");

        Assert.Empty(report.Flags);
        Assert.False(report.Truncated);
    }

    [Fact]
    public async Task 拆單標記_用送出時的單張上限_之後老闆調高上限也照樣標記()
    {
        var s = await SetUpAsync(maxOrderAmount: 1000);
        await AddOrderAsync(s, s.RiceId, 6000, "2026-11-20T02:00:00Z", approvedByManager: true);
        await AddOrderAsync(s, s.RiceId, 6000, "2026-11-23T02:00:00Z", approvedByManager: true);
        // 12 月老闆把上限調成 5000：11 月那兩張單送出時的上限是 1000，仍然是拆單
        var boss = await api.CreateClientAsAsync("boss");
        var policy = (await boss.GetFromJsonAsync<List<PolicyDto>>("/api/approval-policies"))!.Single(p => p.Id == s.PolicyId);
        var update = await boss.PutAsJsonAsync($"/api/approval-policies/{policy.Id}",
            new { maxOrderAmount = 5000m, overReceiptTolerancePercent = 0m, rowVersion = policy.RowVersion });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);

        var flags = (await GetAsync<SplitFlagsDto>(s.Manager, $"/api/reports/split-order-flags?{Period}")).Flags;

        Assert.Equal(1000m, Assert.Single(flags).MaxOrderAmount);
    }

    [Fact]
    public async Task 拆單標記_跨越查詢期間的拆單也會被標記()
    {
        // 11/28 與 12/2 相隔 4 天：老闆照月查報表時，不論查 11 月或 12 月都要看得到
        var s = await SetUpAsync(maxOrderAmount: 1000);
        await AddOrderAsync(s, s.RiceId, 6000, "2026-11-28T02:00:00Z", approvedByManager: true);
        await AddOrderAsync(s, s.RiceId, 6000, "2026-12-02T02:00:00Z", approvedByManager: true);

        var november = (await GetAsync<SplitFlagsDto>(s.Manager, "/api/reports/split-order-flags?from=2026-11-01&to=2026-11-30")).Flags;
        var december = (await GetAsync<SplitFlagsDto>(s.Manager, "/api/reports/split-order-flags?from=2026-12-01&to=2026-12-31")).Flags;

        Assert.Equal(2, Assert.Single(november).Orders.Count);
        Assert.Equal(2, Assert.Single(december).Orders.Count);
    }

    [Fact]
    public async Task 拆單標記_分組不受查詢期間影響_每個月的報表看到相同的組()
    {
        // 三張各 600 元，11/25、11/30、12/4：11/25＋11/30 是一組，11/30＋12/4 也是一組（相隔都在 7 天內）。
        // 不論查 11 月或 12 月，跨到該月的組都要列出，而且同一組在兩個月的內容相同
        var s = await SetUpAsync(maxOrderAmount: 1000);
        var a = await AddOrderAsync(s, s.RiceId, 6000, "2026-11-25T02:00:00Z", approvedByManager: true);
        var b = await AddOrderAsync(s, s.RiceId, 6000, "2026-11-30T02:00:00Z", approvedByManager: true);
        var c = await AddOrderAsync(s, s.RiceId, 6000, "2026-12-04T02:00:00Z", approvedByManager: true);

        var november = (await GetAsync<SplitFlagsDto>(s.Manager, "/api/reports/split-order-flags?from=2026-11-01&to=2026-11-30")).Flags;
        var december = (await GetAsync<SplitFlagsDto>(s.Manager, "/api/reports/split-order-flags?from=2026-12-01&to=2026-12-31")).Flags;

        Assert.Equal([[a, b], [b, c]], november.Select(f => f.Orders.Select(o => o.PurchaseOrderId).ToArray()));
        Assert.Equal([[b, c]], december.Select(f => f.Orders.Select(o => o.PurchaseOrderId).ToArray()));
    }

    [Fact]
    public async Task 拆單標記_短收結案的單只算實收金額_與每週累計相同的口徑()
    {
        // 兩張各叫 600 元，其中一張只收到 100 元就結案：實際採購 700 元，在上限 1000 內，不算拆單
        var s = await SetUpAsync(maxOrderAmount: 1000);
        await AddOrderAsync(s, s.RiceId, 6000, "2026-11-20T02:00:00Z", approvedByManager: true);
        var closed = await AddOrderAsync(s, s.RiceId, 6000, "2026-11-23T02:00:00Z", approvedByManager: true);
        await using (var ctx = db.CreateContext())
        {
            await ctx.PurchaseOrders.Where(o => o.Id == closed).ExecuteUpdateAsync(x => x.SetProperty(o => o.Status, PurchaseOrderStatus.Closed));
            await ctx.PurchaseOrderLines.Where(l => l.PurchaseOrderId == closed).ExecuteUpdateAsync(x => x.SetProperty(l => l.ReceivedQty, 1000m));
        }

        var flags = (await GetAsync<SplitFlagsDto>(s.Manager, $"/api/reports/split-order-flags?{Period}")).Flags;

        Assert.Empty(flags);
    }

    [Fact]
    public async Task 拆單標記_用核准當時的角色_核准的店長之後升職也照樣標記()
    {
        var s = await SetUpAsync(maxOrderAmount: 1000);
        await AddOrderAsync(s, s.RiceId, 6000, "2026-11-20T02:00:00Z", approvedByManager: true);
        await AddOrderAsync(s, s.RiceId, 6000, "2026-11-23T02:00:00Z", approvedByManager: true);
        await using (var ctx = db.CreateContext())   // 12 月這位店長升為老闆
            await ctx.Users.Where(u => u.Id == s.ManagerId).ExecuteUpdateAsync(x => x.SetProperty(u => u.Role, Auth.Roles.Owner));

        var boss = await api.CreateClientAsAsync("boss");
        var flags = (await GetAsync<SplitFlagsDto>(boss, $"/api/reports/split-order-flags?{Period}&storeId={s.StoreId}")).Flags;

        Assert.Single(flags);
    }

    [Fact]
    public async Task 核准時記下核准者當時的角色_送出時記下當時的單張上限()
    {
        var s = await SetUpAsync(maxOrderAmount: 1000);
        var boss = await api.CreateClientAsAsync("boss");
        // 店長在規則內建單並自行核准；老闆直接建單（建立時直接核准）
        var mine = await (await s.Manager.PostAsJsonAsync("/api/purchase-orders",
            new { lines = new[] { new { ingredientId = s.RiceId, quantity = 3000m } } })).Content.ReadFromJsonAsync<OrderDto>();
        Assert.Equal(HttpStatusCode.OK, (await s.Manager.PostAsJsonAsync($"/api/purchase-orders/{mine!.Id}/approve",
            new { rowVersion = mine.RowVersion })).StatusCode);
        var bosses = await (await boss.PostAsJsonAsync("/api/purchase-orders",
            new { storeId = s.StoreId, lines = new[] { new { ingredientId = s.RiceId, quantity = 3000m } } })).Content.ReadFromJsonAsync<OrderDto>();

        await using var ctx = db.CreateContext();
        var saved = await ctx.PurchaseOrders.Where(o => o.Id == mine.Id || o.Id == bosses!.Id)
            .ToDictionaryAsync(o => o.Id, o => (o.ApprovedByRole, o.ApprovalMaxOrderAmount));
        Assert.Equal((Auth.Roles.Manager, (decimal?)1000m), saved[mine.Id]);
        Assert.Equal((Auth.Roles.Owner, (decimal?)null), saved[bosses!.Id]);   // 老闆的單不套用規則（與 AppliedPolicyId 相同）
    }

    // ==================== 權限 ====================

    [Fact]
    public async Task 員工不能看連鎖總部報表()
    {
        var s = await SetUpAsync();
        var staff = await api.CreateClientAsAsync(await TestStores.CreateStaffAsync(db, s.StoreId));

        foreach (var path in new[] { $"store-comparison?{Period}", "inventory-valuation", $"receipt-audit?{Period}", $"split-order-flags?{Period}" })
            Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync($"/api/reports/{path}")).StatusCode);
    }

    // ---------- 測試輔助 ----------

    private record StoreRowDto(int StoreId, string StoreName, int Servings, decimal Sales, decimal FoodCost, decimal? FoodCostPercent,
        decimal PurchaseAmount, decimal InventoryValue, int RejectedReceiptLines);
    private record InventoryItemDto(int IngredientId, decimal Stock, decimal UnitCost, decimal Value);
    private record InventoryValueDto(List<InventoryItemDto> Items, decimal TotalValue, int UnpricedItemCount);
    private record RejectionDto(int GoodsReceiptId, int IngredientId, decimal RejectedQty, string Reason, decimal RejectedAmount);
    private record OrdererReceiptDto(int GoodsReceiptId, int PurchaseOrderId);
    private record ReceiptAuditDto(int TotalReceipts, int ReceiptsWithRejection, List<RejectionDto> Rejections,
        bool RejectionsTruncated, List<OrdererReceiptDto> ReceivedByOrderer, bool ReceivedByOrdererTruncated);
    private record FlagOrderDto(int PurchaseOrderId, decimal Amount);
    private record SplitFlagsDto(List<SplitFlagDto> Flags, bool Truncated);
    private record PolicyDto(int Id, decimal MaxOrderAmount, string RowVersion);
    private record OrderDto(int Id, string RowVersion);
    private record SplitFlagDto(int StoreId, int IngredientId, decimal TotalAmount, decimal MaxOrderAmount, List<FlagOrderDto> Orders);
    private record IdDto(int Id);

    private record Setup(int StoreId, int ManagerId, HttpClient Manager, int RiceId, int EggId, int ProductId, int? PolicyId,
        decimal? MaxOrderAmount);

    /// <summary>所有測試都用固定的過去期間（11 月），資料直接寫入指定的時間</summary>
    private const string Period = "from=2026-11-01&to=2026-11-30";

    /// <summary>
    /// 建立測試門市與店長；白飯（每公克 0.1 元、庫存 10000g）、蛋（每顆 5 元、庫存 100 顆）；
    /// 商品「蛋炒飯」（售價 100、每份成本 30）；指定 maxOrderAmount 時建立平常規則
    /// </summary>
    private async Task<Setup> SetUpAsync(decimal? maxOrderAmount = null)
    {
        var (storeId, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var boss = await api.CreateClientAsAsync("boss");
        var manager = await api.CreateClientAsAsync(managerName);
        var rice = await CreateIngredientAsync(boss, storeId, "白飯", 10000, 0.1m);
        var egg = await CreateIngredientAsync(boss, storeId, "蛋", 100, 5m);
        var product = await (await manager.PostAsJsonAsync("/api/products", new
        {
            name = $"蛋炒飯-{Guid.NewGuid():N}"[..20], price = 100m,
            recipe = new[] { new { ingredientId = rice, quantity = 200m }, new { ingredientId = egg, quantity = 2m } },
        })).Content.ReadFromJsonAsync<IdDto>();
        int? policyId = null;
        if (maxOrderAmount is decimal max)
        {
            var policy = await boss.PostAsJsonAsync("/api/approval-policies", new { storeIds = new[] { storeId }, maxOrderAmount = max });
            policyId = (await policy.Content.ReadFromJsonAsync<List<IdDto>>())!.Single().Id;
        }
        await using var ctx = db.CreateContext();
        var managerId = await ctx.Users.Where(u => u.Username == managerName).Select(u => u.Id).SingleAsync();
        return new Setup(storeId, managerId, manager, rice, egg, product!.Id, policyId, maxOrderAmount);
    }

    private static async Task<int> CreateIngredientAsync(HttpClient boss, int storeId, string name, decimal stock, decimal unitCost)
    {
        var response = await boss.PostAsJsonAsync("/api/ingredients",
            new { name = $"{name}-{Guid.NewGuid():N}"[..20], unit = "g", stock, safetyStock = 0m, unitCost, storeId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<IdDto>())!.Id;
    }

    /// <summary>11/15 的出餐紀錄（蛋炒飯：售價 100、每份成本 30）</summary>
    private async Task AddServeAsync(Setup s, int quantity)
    {
        await using var ctx = db.CreateContext();
        ctx.ServeRecords.Add(new ServeRecord
        {
            StoreId = s.StoreId, ProductId = s.ProductId, Quantity = quantity, UnitPrice = 100m, UnitCost = 30m,
            CreatedAt = new DateTime(2026, 11, 15, 4, 0, 0, DateTimeKind.Utc),
        });
        await ctx.SaveChangesAsync();
    }

    /// <summary>11/15 收到一批白飯（叫貨單價 0.1）；實收的量也加進庫存，與真正的收貨相同</summary>
    private async Task AddReceiptAsync(Setup s, decimal acceptedQty, decimal rejectedQty, string? reason, bool receivedByOrderer = false)
    {
        var at = new DateTime(2026, 11, 15, 2, 0, 0, DateTimeKind.Utc);
        await using var ctx = db.CreateContext();
        var order = new PurchaseOrder
        {
            StoreId = s.StoreId, Status = PurchaseOrderStatus.PartiallyReceived, CreatedByUserId = s.ManagerId,
            CreatedAt = at, SubmittedAt = at, ApprovalReason = "測試",
            Lines = [new PurchaseOrderLine { IngredientId = s.RiceId, OrderedQty = acceptedQty + rejectedQty, ReceivedQty = acceptedQty, UnitCost = 0.1m }],
        };
        ctx.PurchaseOrders.Add(order);
        await ctx.SaveChangesAsync();
        ctx.GoodsReceipts.Add(new GoodsReceipt
        {
            PurchaseOrderId = order.Id, StoreId = s.StoreId, ReceivedByUserId = s.ManagerId, ReceivedAt = at,
            ReceivedByOrderer = receivedByOrderer,
            Lines = [new GoodsReceiptLine { IngredientId = s.RiceId, AcceptedQty = acceptedQty, RejectedQty = rejectedQty, RejectReason = reason }],
        });
        await ctx.SaveChangesAsync();
        await ctx.Ingredients.Where(i => i.Id == s.RiceId).ExecuteUpdateAsync(x => x.SetProperty(i => i.Stock, i => i.Stock + acceptedQty));
    }

    /// <summary>
    /// 直接寫入指定送出時間的已核准叫貨單（一項食材）。
    /// 都是店長層級（套用規則）的單；approvedByManager：由店長自行核准，否則由老闆代為核准
    /// </summary>
    private async Task<int> AddOrderAsync(Setup s, int ingredientId, decimal quantity, string submittedUtc, bool approvedByManager)
    {
        var at = DateTime.Parse(submittedUtc, null, System.Globalization.DateTimeStyles.AdjustToUniversal);
        await using var ctx = db.CreateContext();
        var unitCost = await ctx.Ingredients.Where(i => i.Id == ingredientId).Select(i => i.UnitCost).SingleAsync();
        var order = new PurchaseOrder
        {
            StoreId = s.StoreId, Status = PurchaseOrderStatus.Approved, CreatedByUserId = s.ManagerId,
            CreatedAt = at, SubmittedAt = at, ApprovedAt = at, ApprovalReason = "測試",
            ApprovalLevel = ApprovalLevel.Manager, AppliedPolicyId = s.PolicyId, ApprovalMaxOrderAmount = s.MaxOrderAmount,
            ApprovedByUserId = approvedByManager ? s.ManagerId : 1,   // 1＝種子帳號 boss
            ApprovedByRole = approvedByManager ? Auth.Roles.Manager : Auth.Roles.Owner,
            Lines = [new PurchaseOrderLine { IngredientId = ingredientId, OrderedQty = quantity, UnitCost = unitCost }],
        };
        ctx.PurchaseOrders.Add(order);
        await ctx.SaveChangesAsync();
        return order.Id;
    }

    private static async Task<T> GetAsync<T>(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url} → {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }
}
