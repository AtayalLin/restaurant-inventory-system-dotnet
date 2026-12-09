using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using InventoryApi.Services;

namespace InventoryApi.Tests;

/// <summary>
/// 損耗登記（PR 2-10，設計文件 3.9 節）：固定的原因清單、記下當時單價與登記者、扣庫存；損耗報表；食材消耗報表的損耗欄。
/// </summary>
/// <remarks>
/// 每個測試建立自己的門市（店長、員工、兩項食材），不受其他測試的資料影響。
/// 高麗菜 5000g、單價 0.05／g；豬肉 2000g、單價 0.3／g。
/// </remarks>
[Collection(DatabaseCollection.Name)]
public class WasteTests(DatabaseFixture db, ApiFactory api)
{
    private static string Today => TaipeiCalendar.ToTaipeiDate(DateTime.UtcNow).ToString("yyyy-MM-dd");

    [Fact]
    public async Task 員工登記損耗_扣庫存_記下原因與當時單價與登記者()
    {
        var s = await SetUpAsync();

        var response = await s.Staff.PostAsJsonAsync("/api/waste", new
        {
            lines = new object[]
            {
                new { ingredientId = s.Cabbage, quantity = 200, reason = "Expired", note = "冷藏太久" },
                new { ingredientId = s.Pork, quantity = 100, reason = "Dropped" },
            },
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(4800m, await StockAsync(s.Manager, s.Cabbage));
        Assert.Equal(1900m, await StockAsync(s.Manager, s.Pork));

        // 員工看得到自己門市登記的損耗，但看不到金額；店長看得到當時的單價與金額
        var staffView = await s.Staff.GetFromJsonAsync<JsonElement>($"/api/waste?from={Today}&to={Today}");
        Assert.False(staffView.GetProperty("truncated").GetBoolean());
        var cabbage = staffView.GetProperty("items").EnumerateArray().Single(e => e.GetProperty("ingredientId").GetInt32() == s.Cabbage);
        Assert.Equal(("Expired", "過期腐壞", "冷藏太久", 200m), (cabbage.GetProperty("reason").GetString(), cabbage.GetProperty("reasonText").GetString(),
            cabbage.GetProperty("note").GetString(), cabbage.GetProperty("quantity").GetDecimal()));
        Assert.Equal(s.StaffName, cabbage.GetProperty("createdBy").GetString());
        Assert.Equal(JsonValueKind.Null, cabbage.GetProperty("cost").ValueKind);

        var managerView = await s.Manager.GetFromJsonAsync<JsonElement>($"/api/waste?from={Today}&to={Today}");
        var pork = managerView.GetProperty("items").EnumerateArray().Single(e => e.GetProperty("ingredientId").GetInt32() == s.Pork);
        Assert.Equal((0.3m, 30m), (pork.GetProperty("unitCost").GetDecimal(), pork.GetProperty("cost").GetDecimal()));
    }

    [Fact]
    public async Task 損耗數量超過系統庫存_回422列出品項_全部都不扣()
    {
        var s = await SetUpAsync();

        var response = await s.Staff.PostAsJsonAsync("/api/waste", new
        {
            lines = new object[]
            {
                new { ingredientId = s.Cabbage, quantity = 100, reason = "Expired" },
                new { ingredientId = s.Pork, quantity = 2500, reason = "Expired" },   // 只有 2000g
            },
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("豬肉", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        Assert.Equal(5000m, await StockAsync(s.Manager, s.Cabbage));   // 同一批的其他品項也沒扣
        Assert.Equal(2000m, await StockAsync(s.Manager, s.Pork));
    }

    [Fact]
    public async Task 內容不合理回400_原因只能是固定清單_不能用他店食材()
    {
        var s = await SetUpAsync();

        async Task<HttpStatusCode> Post(object body) => (await s.Staff.PostAsJsonAsync("/api/waste", body)).StatusCode;

        Assert.Equal(HttpStatusCode.BadRequest, await Post(new { lines = new[] { new { ingredientId = s.Cabbage, quantity = 1, reason = "Other" } } }));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new { lines = new[] { new { ingredientId = s.Cabbage, quantity = 0, reason = "Expired" } } }));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new { lines = new[] { new { ingredientId = s.Cabbage, quantity = 1.234m, reason = "Expired" } } }));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new { lines = Array.Empty<object>() }));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new
        {
            lines = new[] { new { ingredientId = s.Cabbage, quantity = 1, reason = "Expired" }, new { ingredientId = s.Cabbage, quantity = 2, reason = "Expired" } },
        }));   // 同一項食材、同一個原因不能出現兩次（請合併）
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new { lines = new object?[] { null } }));   // 空的品項回 400，不是 500
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new { lines = new[] { new { ingredientId = 1, quantity = 1, reason = "Expired" } } }));   // 總店的食材
        Assert.Equal(5000m, await StockAsync(s.Manager, s.Cabbage));
    }

    [Fact]
    public async Task 同一項食材不同原因可以在同一批登記_依合計扣庫存與檢查()
    {
        var s = await SetUpAsync();

        var response = await s.Staff.PostAsJsonAsync("/api/waste", new
        {
            lines = new[]
            {
                new { ingredientId = s.Pork, quantity = 1200, reason = "Expired" },
                new { ingredientId = s.Pork, quantity = 700, reason = "Dropped" },
            },
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(100m, await StockAsync(s.Manager, s.Pork));   // 2000 − 1200 − 700
        Assert.Equal(2, (await response.Content.ReadFromJsonAsync<List<JsonElement>>())!.Count);   // 兩筆紀錄，各自的原因

        // 合計超過庫存時擋下：各自都沒超過（60、60），加起來超過 100
        var over = await s.Staff.PostAsJsonAsync("/api/waste", new
        {
            lines = new[]
            {
                new { ingredientId = s.Pork, quantity = 60, reason = "Expired" },
                new { ingredientId = s.Pork, quantity = 60, reason = "Dropped" },
            },
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, over.StatusCode);
        // 訊息要說出真正的原因（合計 120g 超過庫存 100g），而不是誤導成「剛被其他人扣掉」
        Assert.Contains("損耗 120g、庫存 100g", (await over.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        Assert.Equal(100m, await StockAsync(s.Manager, s.Pork));
    }

    [Fact]
    public async Task 老闆登記損耗要指定門市_系統設定關閉時回403()
    {
        var s = await SetUpAsync();
        var boss = await api.CreateClientAsAsync("boss");

        var noStore = await boss.PostAsJsonAsync("/api/waste", new { lines = new[] { new { ingredientId = s.Cabbage, quantity = 10, reason = "Expired" } } });
        Assert.Equal(HttpStatusCode.BadRequest, noStore.StatusCode);
        var withStore = await boss.PostAsJsonAsync("/api/waste",
            new { storeId = s.StoreId, lines = new[] { new { ingredientId = s.Cabbage, quantity = 10, reason = "Expired" } } });
        Assert.Equal(HttpStatusCode.Created, withStore.StatusCode);

        try
        {
            // 大型連鎖模式：總部不參與日常作業（與建單、收貨相同的設定）
            await boss.PutAsJsonAsync("/api/settings", new { ownerCanCreatePurchaseOrders = false });
            var blocked = await boss.PostAsJsonAsync("/api/waste",
                new { storeId = s.StoreId, lines = new[] { new { ingredientId = s.Cabbage, quantity = 10, reason = "Expired" } } });
            Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        }
        finally
        {
            var restore = await boss.PutAsJsonAsync("/api/settings", new { ownerCanCreatePurchaseOrders = true });
            Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
        }
        Assert.Equal(4990m, await StockAsync(s.Manager, s.Cabbage));
    }

    [Fact]
    public async Task 損耗報表_依原因與食材統計金額_損耗占營業額_員工不能看()
    {
        var s = await SetUpAsync();
        await LogWasteAsync(s, (s.Cabbage, 200m, "Expired"), (s.Pork, 100m, "Expired"), (s.Cabbage, 400m, "StaffMeal"));
        await ServeAsync(s);   // 營業額 100

        var report = await s.Manager.GetFromJsonAsync<JsonElement>($"/api/reports/waste?from={Today}&to={Today}");

        Assert.Equal(60m, report.GetProperty("totalCost").GetDecimal());   // 10 + 30 + 20
        Assert.Equal(100m, report.GetProperty("sales").GetDecimal());
        Assert.Equal(60m, report.GetProperty("wastePercentOfSales").GetDecimal());
        var byReason = report.GetProperty("byReason").EnumerateArray()
            .Select(r => (r.GetProperty("reason").GetString(), r.GetProperty("entries").GetInt32(), r.GetProperty("cost").GetDecimal(), r.GetProperty("sharePercent").GetDecimal()))
            .ToArray();
        Assert.Equal([("Expired", 2, 40m, 66.7m), ("StaffMeal", 1, 20m, 33.3m)], byReason);   // 依金額由高到低
        var byIngredient = report.GetProperty("byIngredient").EnumerateArray()
            .Select(r => (r.GetProperty("ingredientId").GetInt32(), r.GetProperty("quantity").GetDecimal(), r.GetProperty("cost").GetDecimal()))
            .ToArray();
        Assert.Equal([(s.Pork, 100m, 30m), (s.Cabbage, 600m, 30m)], byIngredient);   // 金額相同時依名稱

        Assert.Equal(HttpStatusCode.Forbidden, (await s.Staff.GetAsync($"/api/reports/waste?from={Today}&to={Today}")).StatusCode);
    }

    [Fact]
    public async Task 食材消耗報表加上損耗_進貨減用量減損耗加調整等於庫存變化()
    {
        var s = await SetUpAsync();
        await ServeAsync(s);                                          // 高麗菜用 300、豬肉用 100
        await LogWasteAsync(s, (s.Cabbage, 200m, "Expired"));        // 高麗菜損耗 200

        var rows = await s.Manager.GetFromJsonAsync<List<JsonElement>>($"/api/reports/consumption?from={Today}&to={Today}");
        var cabbage = rows!.Single(r => r.GetProperty("ingredientId").GetInt32() == s.Cabbage);

        Assert.Equal((300m, 200m, 10m), (cabbage.GetProperty("theoreticalUsage").GetDecimal(),
            cabbage.GetProperty("wastedQty").GetDecimal(), cabbage.GetProperty("wasteCost").GetDecimal()));
        var change = cabbage.GetProperty("receivedQty").GetDecimal() - cabbage.GetProperty("theoreticalUsage").GetDecimal()
                     - cabbage.GetProperty("wastedQty").GetDecimal() + cabbage.GetProperty("adjustedQty").GetDecimal();
        Assert.Equal(await StockAsync(s.Manager, s.Cabbage), change);   // 從 0 開始：建立食材時的期初庫存 5000 記在「調整」
    }

    [Fact]
    public async Task 有損耗紀錄的食材不能刪除()
    {
        var s = await SetUpAsync();
        await LogWasteAsync(s, (s.Pork, 10m, "Dropped"));
        var boss = await api.CreateClientAsAsync("boss");

        var delete = await boss.DeleteAsync($"/api/ingredients/{s.Pork}");

        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
    }

    [Fact]
    public async Task 同時送出兩次損耗_庫存只夠一次_只有一筆成功且不會變成負數()
    {
        // 真的同時送出、重複 5 輪：扣庫存的 UPDATE 帶有「扣完不能小於 0」的條件，第二筆影響 0 筆就整批回滾
        var s = await SetUpAsync();
        var other = await api.CreateClientAsAsync(s.StaffName);
        for (var round = 0; round < 5; round++)
        {
            var stock = await StockAsync(s.Manager, s.Pork);
            var amount = Math.Floor(stock / 2) + 1;   // 兩筆加起來超過庫存（取整數，符合小數兩位的限制）
            var results = await Task.WhenAll(
                s.Staff.PostAsJsonAsync("/api/waste", new { lines = new[] { new { ingredientId = s.Pork, quantity = amount, reason = "Expired" } } }),
                other.PostAsJsonAsync("/api/waste", new { lines = new[] { new { ingredientId = s.Pork, quantity = amount, reason = "Expired" } } }));

            Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Created));
            Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.UnprocessableEntity));
            Assert.Equal(stock - amount, await StockAsync(s.Manager, s.Pork));
        }
    }

    [Fact]
    public async Task 同一個請求編號重送_只扣一次庫存_回傳第一次的結果()
    {
        // 連點兩下、或網路逾時後前端重送：同一個 requestId 只算一次（冪等鍵）
        var s = await SetUpAsync();
        var body = new { requestId = Guid.NewGuid(), lines = new[] { new { ingredientId = s.Cabbage, quantity = 200, reason = "Expired" } } };

        var first = await s.Staff.PostAsJsonAsync("/api/waste", body);
        var again = await s.Staff.PostAsJsonAsync("/api/waste", body);

        Assert.True(first.IsSuccessStatusCode && again.IsSuccessStatusCode);
        var firstIds = (await first.Content.ReadFromJsonAsync<List<JsonElement>>())!.Select(e => e.GetProperty("id").GetInt32());
        var againIds = (await again.Content.ReadFromJsonAsync<List<JsonElement>>())!.Select(e => e.GetProperty("id").GetInt32());
        Assert.Equal(firstIds, againIds);
        Assert.Equal(4800m, await StockAsync(s.Manager, s.Cabbage));   // 只扣一次
    }

    [Fact]
    public async Task 重送時剩下的庫存已經不夠_仍回傳第一次的結果而不是422()
    {
        // 第一次扣掉 1950g 後只剩 50g：重送的請求要先認出「已經登記過」，而不是被庫存檢查擋成 422，
        // 否則前端會以為登記失敗，讓使用者再登記一次
        var s = await SetUpAsync();
        var body = new { requestId = Guid.NewGuid(), lines = new[] { new { ingredientId = s.Pork, quantity = 1950, reason = "Expired" } } };

        var first = await s.Staff.PostAsJsonAsync("/api/waste", body);
        var again = await s.Staff.PostAsJsonAsync("/api/waste", body);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.True(again.IsSuccessStatusCode, $"重送得到 {(int)again.StatusCode}");
        Assert.Equal(50m, await StockAsync(s.Manager, s.Pork));
    }

    [Fact]
    public async Task 同一個請求編號送了不同的內容_回422_不會把第一次的結果當成這次的成功()
    {
        var s = await SetUpAsync();
        var requestId = Guid.NewGuid();
        var first = await s.Staff.PostAsJsonAsync("/api/waste",
            new { requestId, lines = new[] { new { ingredientId = s.Cabbage, quantity = 200, reason = "Expired" } } });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var different = await s.Staff.PostAsJsonAsync("/api/waste",
            new { requestId, lines = new[] { new { ingredientId = s.Pork, quantity = 5, reason = "Dropped" } } });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, different.StatusCode);
        Assert.Equal(2000m, await StockAsync(s.Manager, s.Pork));        // 第二次的內容沒有被當成已登記
        Assert.Equal(4800m, await StockAsync(s.Manager, s.Cabbage));
    }

    [Fact]
    public async Task 同一個請求編號同時送出兩批完全不同的內容_只有一批寫入_另一批回422()
    {
        // 品項完全不重疊時唯一索引擋不住（鍵不衝突）：靠「這個人＋這個編號」的鎖讓兩個請求排隊。真的同時送出、重複 5 輪
        var s = await SetUpAsync();
        var other = await api.CreateClientAsAsync(s.StaffName);
        for (var round = 0; round < 5; round++)
        {
            var (cabbage, pork) = (await StockAsync(s.Manager, s.Cabbage), await StockAsync(s.Manager, s.Pork));
            var requestId = Guid.NewGuid();

            var results = await Task.WhenAll(
                s.Staff.PostAsJsonAsync("/api/waste", new { requestId, lines = new[] { new { ingredientId = s.Cabbage, quantity = 10, reason = "Expired" } } }),
                other.PostAsJsonAsync("/api/waste", new { requestId, lines = new[] { new { ingredientId = s.Pork, quantity = 10, reason = "Dropped" } } }));

            Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Created));
            Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.UnprocessableEntity));
            var deducted = (cabbage - await StockAsync(s.Manager, s.Cabbage)) + (pork - await StockAsync(s.Manager, s.Pork));
            Assert.Equal(10m, deducted);   // 只扣了其中一批
        }
    }

    [Fact]
    public async Task 重送時改了備註_回422_不會留下舊備註卻回成功()
    {
        var s = await SetUpAsync();
        var requestId = Guid.NewGuid();
        await s.Staff.PostAsJsonAsync("/api/waste",
            new { requestId, lines = new[] { new { ingredientId = s.Cabbage, quantity = 10, reason = "Expired", note = "冷藏太久" } } });

        var changed = await s.Staff.PostAsJsonAsync("/api/waste",
            new { requestId, lines = new[] { new { ingredientId = s.Cabbage, quantity = 10, reason = "Expired", note = "冰箱故障" } } });
        var sameNote = await s.Staff.PostAsJsonAsync("/api/waste",
            new { requestId, lines = new[] { new { ingredientId = s.Cabbage, quantity = 10, reason = "Expired", note = " 冷藏太久 " } } });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, changed.StatusCode);
        Assert.True(sameNote.IsSuccessStatusCode);   // 前後空白不算不同
        Assert.Equal(4990m, await StockAsync(s.Manager, s.Cabbage));
    }

    [Fact]
    public async Task 請求編號不能是全零()
    {
        // 用戶端忘了設定時常送出全零；接受的話，之後每一次登記都會被當成同一個請求的重送
        var s = await SetUpAsync();

        var response = await s.Staff.PostAsJsonAsync("/api/waste",
            new { requestId = Guid.Empty, lines = new[] { new { ingredientId = s.Cabbage, quantity = 1, reason = "Expired" } } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task 同時送出兩次相同的請求編號_只扣一次庫存()
    {
        // 真的同時送出、重複 5 輪：兩個請求都檢查不到對方時，由唯一索引擋下後寫入的那一個，回傳先寫入的結果
        var s = await SetUpAsync();
        var other = await api.CreateClientAsAsync(s.StaffName);
        for (var round = 0; round < 5; round++)
        {
            var stock = await StockAsync(s.Manager, s.Cabbage);
            var body = new { requestId = Guid.NewGuid(), lines = new[] { new { ingredientId = s.Cabbage, quantity = 10, reason = "Dropped" } } };

            var results = await Task.WhenAll(s.Staff.PostAsJsonAsync("/api/waste", body), other.PostAsJsonAsync("/api/waste", body));

            Assert.All(results, r => Assert.True(r.IsSuccessStatusCode, $"第 {round + 1} 輪：{(int)r.StatusCode}"));
            Assert.Equal(stock - 10m, await StockAsync(s.Manager, s.Cabbage));
        }
    }

    [Fact]
    public async Task 不同的人剛好用了相同的請求編號_各自登記互不影響()
    {
        var s = await SetUpAsync();
        var anotherStaff = await api.CreateClientAsAsync(await TestStores.CreateStaffAsync(db, s.StoreId));
        var requestId = Guid.NewGuid();

        var mine = await s.Staff.PostAsJsonAsync("/api/waste",
            new { requestId, lines = new[] { new { ingredientId = s.Cabbage, quantity = 10, reason = "Expired" } } });
        var theirs = await anotherStaff.PostAsJsonAsync("/api/waste",
            new { requestId, lines = new[] { new { ingredientId = s.Cabbage, quantity = 10, reason = "Expired" } } });

        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.Created), (mine.StatusCode, theirs.StatusCode));
        Assert.Equal(4980m, await StockAsync(s.Manager, s.Cabbage));   // 兩筆都扣
    }

    // ---------- 測試輔助 ----------

    private record Setup(int StoreId, HttpClient Manager, HttpClient Staff, string StaffName, int Cabbage, int Pork, int Product);

    private async Task<Setup> SetUpAsync()
    {
        var (storeId, managerName) = await TestStores.CreateStoreWithManagerAsync(db);
        var staffName = await TestStores.CreateStaffAsync(db, storeId);
        var boss = await api.CreateClientAsAsync("boss");
        var manager = await api.CreateClientAsAsync(managerName);
        var staff = await api.CreateClientAsAsync(staffName);
        var cabbage = await CreateIngredientAsync(boss, storeId, "高麗菜", 5000m, 0.05m);
        var pork = await CreateIngredientAsync(boss, storeId, "豬肉", 2000m, 0.3m);
        // 商品：售價 100，配方高麗菜 300g、豬肉 100g
        var product = await manager.PostAsJsonAsync("/api/products", new
        {
            name = $"炒高麗菜-{Guid.NewGuid():N}"[..20], price = 100m,
            recipe = new[] { new { ingredientId = cabbage, quantity = 300m }, new { ingredientId = pork, quantity = 100m } },
        });
        Assert.Equal(HttpStatusCode.Created, product.StatusCode);
        var productId = (await product.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        return new Setup(storeId, manager, staff, staffName, cabbage, pork, productId);
    }

    private static async Task<int> CreateIngredientAsync(HttpClient boss, int storeId, string name, decimal stock, decimal unitCost)
    {
        var response = await boss.PostAsJsonAsync("/api/ingredients",
            new { name = $"{name}-{Guid.NewGuid():N}"[..20], unit = "g", stock, safetyStock = 0, unitCost, storeId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    private static async Task LogWasteAsync(Setup s, params (int IngredientId, decimal Quantity, string Reason)[] lines)
    {
        foreach (var line in lines)
        {
            var response = await s.Staff.PostAsJsonAsync("/api/waste",
                new { lines = new[] { new { ingredientId = line.IngredientId, quantity = line.Quantity, reason = line.Reason } } });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
    }

    private static async Task ServeAsync(Setup s)
    {
        var response = await s.Staff.PostAsJsonAsync($"/api/products/{s.Product}/serve", new { quantity = 1 });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<decimal> StockAsync(HttpClient client, int ingredientId) =>
        (await client.GetFromJsonAsync<JsonElement>($"/api/ingredients/{ingredientId}")).GetProperty("stock").GetDecimal();
}
