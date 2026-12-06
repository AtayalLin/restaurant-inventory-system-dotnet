using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using InventoryApi.Auth;
using InventoryApi.Dtos;
using InventoryApi.Models;

namespace InventoryApi.Tests;

/// <summary>
/// 權限清單（PR 2-8）：登入與 /api/auth/me 回傳「這個人能做什麼」，前端依此決定顯示哪些區塊與按鈕。
/// </summary>
/// <remarks>
/// 最重要的是「清單與 API 實際的權限一致」：清單說可以、API 卻回 403，前端就會顯示一個按了會失敗的按鈕；
/// 清單說不行、API 卻允許，代表權限比畫面上看到的大。所以每一項權限都用一個「探測請求」實際呼叫 API 比對。
/// </remarks>
[Collection(DatabaseCollection.Name)]
public class PermissionTests(DatabaseFixture db, ApiFactory api)
{
    private static readonly string[] OwnerExpected =
    [
        Permissions.Serve, Permissions.IngredientsView, Permissions.IngredientsManage, Permissions.IngredientsManageHeadquarters,
        Permissions.CostsView, Permissions.ProductsView, Permissions.ProductsManage, Permissions.ProductsManageHeadquarters,
        Permissions.PurchaseOrdersView, Permissions.PurchaseOrdersCreate, Permissions.PurchaseOrdersApprove,
        Permissions.PurchaseOrdersApproveOwnerLevel, Permissions.PurchaseOrdersCancel, Permissions.PurchaseOrdersClose, Permissions.ReceiptsCreate,
        Permissions.WasteLog, Permissions.InventoryCountsCount, Permissions.InventoryCountsManage, Permissions.InventoryCountsConfirm,
        Permissions.StockLevelsManage, Permissions.ApprovalPoliciesView, Permissions.ApprovalPoliciesManage,
        Permissions.SettingsManage, Permissions.ReportsLowStock, Permissions.ReportsOperations, Permissions.ReportsChain,
    ];

    private static readonly string[] ManagerExpected =
        OwnerExpected.Except([Permissions.IngredientsManageHeadquarters, Permissions.ProductsManageHeadquarters,
            Permissions.PurchaseOrdersApproveOwnerLevel,
            Permissions.ApprovalPoliciesManage, Permissions.SettingsManage]).ToArray();

    private static readonly string[] StaffExpected =
    [
        Permissions.Serve, Permissions.IngredientsView, Permissions.ProductsView, Permissions.PurchaseOrdersView,
        Permissions.ReceiptsCreate, Permissions.WasteLog, Permissions.InventoryCountsCount, Permissions.ReportsLowStock,
    ];

    [Fact]
    public async Task 登入與me都回傳權限清單_老闆店長員工各不相同()
    {
        foreach (var (username, expected) in new[] { ("boss", OwnerExpected), ("manager1", ManagerExpected), ("staff1", StaffExpected) })
        {
            var login = await LoginAsync(username);
            var client = await api.CreateClientAsAsync(username);
            var me = await client.GetFromJsonAsync<CurrentUserResponse>("/api/auth/me");

            Assert.Equal(expected.Order(), login.Permissions.Order());
            Assert.Equal(expected.Order(), me!.Permissions.Order());
        }
    }

    [Fact]
    public async Task 關閉老闆可以建單後_老闆的權限清單沒有建單與收貨_重新查詢me就會更新()
    {
        var boss = await api.CreateClientAsAsync("boss");
        // 設定開啟時，老闆建立一張單（老闆建的單直接核准），之後用來確認「關閉後收貨回 403」
        var (storeId, _, ingredientId) = await CreateStoreWithIngredientAsync();
        var created = await boss.PostAsJsonAsync("/api/purchase-orders",
            new { storeId, lines = new[] { new { ingredientId, quantity = 10 } } });
        var approved = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Approved", approved.GetProperty("status").GetString());
        try
        {
            var off = await boss.PutAsJsonAsync("/api/settings", new { ownerCanCreatePurchaseOrders = false });
            Assert.Equal(HttpStatusCode.OK, off.StatusCode);

            var me = await boss.GetFromJsonAsync<CurrentUserResponse>("/api/auth/me");   // 同一個 Token，重新查詢就反映新設定

            Assert.DoesNotContain(Permissions.PurchaseOrdersCreate, me!.Permissions);
            Assert.DoesNotContain(Permissions.ReceiptsCreate, me.Permissions);
            Assert.DoesNotContain(Permissions.WasteLog, me.Permissions);   // 登記損耗也是日常作業（PR 2-10）
            Assert.DoesNotContain(Permissions.InventoryCountsCount, me.Permissions);   // 盤點也是（PR 2-11）
            Assert.DoesNotContain(Permissions.InventoryCountsManage, me.Permissions);
            Assert.Contains(Permissions.InventoryCountsConfirm, me.Permissions);   // 確認、退回盤點屬於檢視，不受設定影響
            // 退回重盤、取消跟著確認：差異超過門檻只有老闆能確認，老闆也要能退回、取消（不存在的單回 404，不是設定擋下的 403）
            Assert.Equal(HttpStatusCode.NotFound,
                (await boss.PostAsJsonAsync("/api/inventory-counts/999999/return", new { reason = "探測" })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await boss.PostAsJsonAsync("/api/inventory-counts/999999/cancel", new { reason = "探測" })).StatusCode);
            Assert.Contains(Permissions.PurchaseOrdersApprove, me.Permissions);   // 核准、結案不受這個設定影響
            Assert.Contains(Permissions.PurchaseOrdersClose, me.Permissions);
            // 清單與 API 一致：沒有建單權限時，建單回 403（服務層先檢查設定，再檢查其他內容）
            var create = await boss.PostAsJsonAsync("/api/purchase-orders",
                new { lines = new[] { new { ingredientId = 999_999, quantity = 1 } } });
            Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
            // 收貨也一樣：用一張真的存在、已核准的單（不存在的單會先回 404，驗證不到設定）
            var receive = await boss.PostAsJsonAsync($"/api/purchase-orders/{approved.GetProperty("id").GetInt32()}/receipts", new
            {
                rowVersion = approved.GetProperty("rowVersion").GetString(),
                lines = new[] { new { ingredientId, acceptedQty = 1 } },
            });
            Assert.Equal(HttpStatusCode.Forbidden, receive.StatusCode);
        }
        finally
        {
            // 其他測試都以「設定開啟」為前提：還原失敗要在這裡就看出來，而不是讓後面的測試一連串失敗
            var restore = await boss.PutAsJsonAsync("/api/settings", new { ownerCanCreatePurchaseOrders = true });
            Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
        }
    }

    [Fact]
    public async Task 權限清單只包含已定義的權限名稱_沒有重複()
    {
        foreach (var username in new[] { "boss", "manager1", "staff1" })
        {
            var login = await LoginAsync(username);
            Assert.All(login.Permissions, p => Assert.Contains(p, Permissions.All));
            Assert.Equal(login.Permissions.Count, login.Permissions.Distinct().Count());
        }
    }

    /// <summary>
    /// 每一項權限 × 三種身分 × 系統設定「老闆可以建單」開／關：清單裡有這項權限 ⇔ 探測請求不會回 403。
    /// 設定也要兩種都測：大型連鎖模式（關閉）下老闆的清單比較少，那份清單一樣要和 API 一致
    /// </summary>
    [Theory]
    [MemberData(nameof(Probes))]
    public async Task 權限清單與API實際的權限一致(string permission, string username, bool ownerCanCreatePurchaseOrders)
    {
        var boss = await api.CreateClientAsAsync("boss");
        try
        {
            if (!ownerCanCreatePurchaseOrders)
                Assert.Equal(HttpStatusCode.OK,
                    (await boss.PutAsJsonAsync("/api/settings", new { ownerCanCreatePurchaseOrders = false })).StatusCode);
            var login = await LoginAsync(username);
            var client = await api.CreateClientAsAsync(username);
            var hasPermission = login.Permissions.Contains(permission);

            var allowed = await ProbeAsync(client, permission, username);

            Assert.True(hasPermission == allowed,
                $"設定{(ownerCanCreatePurchaseOrders ? "開啟" : "關閉")}時，{username} 的權限清單{(hasPermission ? "有" : "沒有")} {permission}，" +
                $"但 API 實際上{(allowed ? "允許" : "拒絕")}");
        }
        finally
        {
            if (!ownerCanCreatePurchaseOrders)
                Assert.Equal(HttpStatusCode.OK,
                    (await boss.PutAsJsonAsync("/api/settings", new { ownerCanCreatePurchaseOrders = true })).StatusCode);
        }
    }

    public static TheoryData<string, string, bool> Probes()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var setting in new[] { true, false })
            foreach (var permission in Permissions.All)
                foreach (var username in new[] { "boss", "manager1", "staff1" })
                    data.Add(permission, username, setting);
        return data;
    }

    /// <summary>
    /// 用不會留下資料的請求探測 API 是否允許：
    /// 不存在的 Id（允許時 404）、不完整的內容（允許時 400）、唯讀的查詢（允許時 200）；拒絕時都是 403。
    /// 「看得到成本」不是擋 API，而是回應中的單價有沒有值，所以另外判斷。
    /// </summary>
    private async Task<bool> ProbeAsync(HttpClient client, string permission, string username)
    {
        const string period = "from=2026-01-01&to=2026-01-01";
        var response = permission switch
        {
            Permissions.Serve => await client.PostAsJsonAsync("/api/products/999999/serve", new { quantity = 1 }),
            Permissions.IngredientsView => await client.GetAsync("/api/ingredients"),
            Permissions.IngredientsManage => await client.PostAsJsonAsync("/api/ingredients", new { }),
            // 帶單價、不帶門市：老闆 → 400（要指定門市）；店長 → 403（單價由總部設定）
            Permissions.IngredientsManageHeadquarters => await client.PostAsJsonAsync("/api/ingredients",
                new { name = "權限探測", unit = "g", stock = 0, safetyStock = 0, minOrderQty = 0, unitCost = 1 }),
            Permissions.CostsView => null,
            Permissions.ProductsView => await client.GetAsync("/api/products"),
            Permissions.ProductsManage => await client.PostAsJsonAsync("/api/products", new { }),
            // 修改總部商品（種子資料的商品 1）並帶過期的版本號：老闆 → 409（權限通過、版本不符），店長、員工 → 403；不會寫入
            Permissions.ProductsManageHeadquarters => await client.PutAsJsonAsync("/api/products/1", new
            {
                name = "權限探測", recipe = new[] { new { ingredientId = 1, quantity = 1 } }, rowVersion = "AAAAAAAAAAA=",
            }),
            Permissions.PurchaseOrdersView => await client.GetAsync("/api/purchase-orders?take=1"),
            // 不存在的食材：允許時 400（店長：食材不存在；老闆：要指定門市），不會建立任何單據
            Permissions.PurchaseOrdersCreate => await client.PostAsJsonAsync("/api/purchase-orders",
                new { lines = new[] { new { ingredientId = 999_999, quantity = 1 } } }),
            Permissions.PurchaseOrdersApprove => await client.PostAsJsonAsync("/api/purchase-orders/999999/approve",
                new { rowVersion = "AAAAAAAAAAA=" }),
            Permissions.PurchaseOrdersApproveOwnerLevel => await ProbeApproveOwnerLevelAsync(username),
            Permissions.PurchaseOrdersCancel => await client.PostAsJsonAsync("/api/purchase-orders/999999/cancel", new { }),
            Permissions.PurchaseOrdersClose => await client.PostAsJsonAsync("/api/purchase-orders/999999/close", new { reason = "探測" }),
            Permissions.ReceiptsCreate => await ProbeReceiveAsync(username),
            // 不存在的食材：允許時 400（店長、員工：食材不存在；老闆：要指定門市）；老闆在設定關閉時先回 403，不會扣任何庫存
            // 盤點（PR 2-11）：不存在的盤點單。允許時 404；拒絕時 403（老闆在設定關閉時，服務層先回 403、不會查盤點單）
            Permissions.InventoryCountsCount => await client.PutAsJsonAsync("/api/inventory-counts/999999/lines",
                new { lines = new[] { new { ingredientId = 1, countedQty = 1 } } }),
            // 不存在的門市與食材：允許時 400（店長：食材不在自己門市；老闆：門市不存在），不會建立盤點單
            Permissions.InventoryCountsManage => await client.PostAsJsonAsync("/api/inventory-counts",
                new { storeId = 999_999, ingredientIds = new[] { 999_999 } }),
            Permissions.InventoryCountsConfirm => await client.PostAsJsonAsync("/api/inventory-counts/999999/confirm",
                new { rowVersion = "AAAAAAAAAAA=" }),
            Permissions.WasteLog => await client.PostAsJsonAsync("/api/waste",
                new { lines = new[] { new { ingredientId = 999_999, quantity = 1, reason = "Expired" } } }),
            Permissions.StockLevelsManage => await client.GetAsync("/api/stock-level-campaigns"),
            Permissions.ApprovalPoliciesView => await client.GetAsync("/api/approval-policies"),
            Permissions.ApprovalPoliciesManage => await client.PostAsJsonAsync("/api/approval-policies", new { }),
            Permissions.SettingsManage => await client.PutAsJsonAsync("/api/settings", new { }),
            Permissions.ReportsLowStock => await client.GetAsync("/api/reports/low-stock"),
            Permissions.ReportsOperations => await client.GetAsync($"/api/reports/daily-summary?{period}"),
            Permissions.ReportsChain => await client.GetAsync($"/api/reports/store-comparison?{period}"),
            _ => throw new InvalidOperationException($"權限 {permission} 沒有探測請求：新增權限時要在這裡加上對應的 API"),
        };

        if (permission == Permissions.CostsView)
        {
            var ingredients = await client.GetFromJsonAsync<List<JsonElement>>("/api/ingredients");
            return ingredients!.Any(i => i.GetProperty("unitCost").ValueKind != JsonValueKind.Null);
        }
        Assert.NotEqual(HttpStatusCode.InternalServerError, response!.StatusCode);
        return response.StatusCode != HttpStatusCode.Forbidden;
    }

    /// <summary>
    /// 「核准超出規則的單」要用一張真的需要老闆核准的單來探測：在測試門市建單（沒有規則 → 老闆層級），
    /// 再由同一種身分的帳號核准。店長、員工用該門市的帳號（他店的單會先回 404，驗證不到權限）
    /// </summary>
    private async Task<HttpResponseMessage> ProbeApproveOwnerLevelAsync(string username)
    {
        var (storeId, managerName, ingredientId) = await CreateStoreWithIngredientAsync();
        var manager = await api.CreateClientAsAsync(managerName);
        var created = await manager.PostAsJsonAsync("/api/purchase-orders", new { lines = new[] { new { ingredientId, quantity = 10 } } });
        var order = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Owner", order.GetProperty("approvalLevel").GetString());

        var prober = username switch
        {
            "boss" => await api.CreateClientAsAsync("boss"),
            "staff1" => await api.CreateClientAsAsync(await TestStores.CreateStaffAsync(db, storeId)),
            _ => manager,
        };
        return await prober.PostAsJsonAsync($"/api/purchase-orders/{order.GetProperty("id").GetInt32()}/approve",
            new { rowVersion = order.GetProperty("rowVersion").GetString() });
    }

    /// <summary>
    /// 「收貨」要用一張真的已核准的單來探測：不存在的單會先回 404，驗證不到「老闆可以建單」設定。
    /// 店長建單（沒有規則 → 老闆層級）、老闆核准（核准不受設定影響），再由同一種身分的帳號收貨
    /// </summary>
    private async Task<HttpResponseMessage> ProbeReceiveAsync(string username)
    {
        var (storeId, managerName, ingredientId) = await CreateStoreWithIngredientAsync();
        var manager = await api.CreateClientAsAsync(managerName);
        var created = await (await manager.PostAsJsonAsync("/api/purchase-orders",
            new { lines = new[] { new { ingredientId, quantity = 10 } } })).Content.ReadFromJsonAsync<JsonElement>();
        var boss = await api.CreateClientAsAsync("boss");
        var approvedResponse = await boss.PostAsJsonAsync($"/api/purchase-orders/{created.GetProperty("id").GetInt32()}/approve",
            new { rowVersion = created.GetProperty("rowVersion").GetString() });
        Assert.Equal(HttpStatusCode.OK, approvedResponse.StatusCode);
        var approved = await approvedResponse.Content.ReadFromJsonAsync<JsonElement>();

        var prober = username switch
        {
            "boss" => boss,
            "staff1" => await api.CreateClientAsAsync(await TestStores.CreateStaffAsync(db, storeId)),
            _ => manager,
        };
        return await prober.PostAsJsonAsync($"/api/purchase-orders/{approved.GetProperty("id").GetInt32()}/receipts", new
        {
            rowVersion = approved.GetProperty("rowVersion").GetString(),
            lines = new[] { new { ingredientId, acceptedQty = 1 } },
        });
    }

    /// <summary>建立測試門市（沒有核准規則）、店長與一項有單價的食材</summary>
    private async Task<(int StoreId, string ManagerName, int IngredientId)> CreateStoreWithIngredientAsync()
    {
        var (storeId, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        await using var ctx = db.CreateContext();
        var ingredient = new Ingredient { StoreId = storeId, Name = "權限探測食材", Unit = "g", Stock = 0, UnitCost = 1m };
        ctx.Ingredients.Add(ingredient);
        await ctx.SaveChangesAsync();
        return (storeId, managerName, ingredient.Id);
    }

    private async Task<LoginResponse> LoginAsync(string username)
    {
        var response = await api.CreateClient().PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Username = username, Password = ApiFactory.DemoPassword });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
    }
}
