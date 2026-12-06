using System.Security.Claims;
using InventoryApi.Auth;
using InventoryApi.Controllers;
using InventoryApi.Data;
using InventoryApi.Dtos;
using InventoryApi.Models;
using InventoryApi.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace InventoryApi.Tests;

/// <summary>
/// 競態情境（race condition）的測試：程式「先檢查、再寫入」之間，剛好有別人改了資料。
/// </summary>
/// <remarks>
/// 這類問題靠兩個請求同時送出很難穩定重現（多數時候其中一個會先完成）。
/// 這裡用 <see cref="OtherUserInterceptor"/>：在 SaveChanges 送出 SQL 的前一刻（或剛完成時），
/// 先用另一條連線執行「另一位使用者的操作」，讓競態每次都必定發生。
/// 驗證重點：資料庫約束擋下寫入時，API 要回傳清楚的業務結果，而不是未處理的例外（HTTP 500）。
/// </remarks>
[Collection(DatabaseCollection.Name)]
public class RaceConditionTests(DatabaseFixture fx, ApiFactory api)
{
    private const int HeadStoreId = 1;
    private const int Cabbage = 1;

    [Fact]
    public async Task 出餐時商品剛好被刪除_回傳找不到商品且不扣庫存()
    {
        var productId = await CreateStoreProductAsync();
        await SetCabbageStockAsync(99999m);

        // 出餐流程已讀到商品、準備寫入時，另一位店長把商品刪掉
        await using var db = CreateContextWithInterceptor(async other =>
            await other.Products.Where(p => p.Id == productId).ExecuteDeleteAsync());

        var result = await new InventoryService(db, TimeProvider.System).ServeAsync(productId, quantity: 1, storeId: HeadStoreId);

        Assert.Equal(ServeStatus.ProductNotFound, result.Status);
        Assert.Equal(99999m, await GetCabbageStockAsync());   // 整筆交易回滾，庫存沒有被扣
    }

    [Fact]
    public async Task 建立商品時剛好有人建立同名商品_回傳名稱衝突()
    {
        var name = UniqueName();

        // 名稱檢查已通過、準備寫入時，另一位店長搶先建立了同名商品
        await using var db = CreateContextWithInterceptor(async other =>
        {
            other.Products.Add(new Product { StoreId = HeadStoreId, Name = name, Source = ProductSource.StoreExclusive });
            await other.SaveChangesAsync();
        });

        var result = await new ProductService(db).CreateAsync(NewRequest(name), storeScope: HeadStoreId);

        Assert.Equal(ResultStatus.Conflict, result.Status);
    }

    [Fact]
    public async Task 刪除商品時剛好有人出餐_回傳衝突且商品保留()
    {
        var productId = await CreateStoreProductAsync();

        // 「沒有出餐紀錄」的檢查已通過、準備刪除時，店員剛好出了一份
        await using var db = CreateContextWithInterceptor(async other =>
        {
            other.ServeRecords.Add(new ServeRecord { StoreId = HeadStoreId, ProductId = productId, Quantity = 1 });
            await other.SaveChangesAsync();
        });

        var result = await new ProductService(db).DeleteAsync(productId, storeScope: HeadStoreId);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        await using var check = fx.CreateContext();
        Assert.True(await check.Products.AnyAsync(p => p.Id == productId));
    }

    [Fact]
    public async Task 修改配方時用到的食材剛好被刪除_回傳輸入錯誤()
    {
        var productId = await CreateStoreProductAsync();
        var newIngredientId = await CreateIngredientAsync();

        // 配方檢查已通過、準備寫入時，另一位店長把新配方要用的食材刪掉
        await using var db = CreateContextWithInterceptor(async other =>
            await other.Ingredients.Where(i => i.Id == newIngredientId).ExecuteDeleteAsync());

        var result = await new ProductService(db).UpdateAsync(productId,
            await NewUpdateAsync(productId, UniqueName(), newIngredientId), storeScope: HeadStoreId);

        Assert.Equal(ResultStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task 兩人同時把同一食材加進配方_後寫入的回傳衝突()
    {
        var productId = await CreateStoreProductAsync();   // 原配方只有高麗菜
        var newIngredientId = await CreateIngredientAsync();

        // 準備寫入時，另一位店長搶先把同一個食材加進了這個商品的配方
        await using var db = CreateContextWithInterceptor(async other =>
        {
            other.RecipeItems.Add(new RecipeItem { ProductId = productId, IngredientId = newIngredientId, Quantity = 5 });
            await other.SaveChangesAsync();
        });

        var result = await new ProductService(db).UpdateAsync(productId,
            await NewUpdateAsync(productId, UniqueName(), Cabbage, newIngredientId), storeScope: HeadStoreId);

        Assert.Equal(ResultStatus.Conflict, result.Status);
    }

    [Fact]
    public async Task 調整門市設定時商品剛好被刪除_回傳找不到商品()
    {
        var productId = await CreateStoreProductAsync();

        await using var db = CreateContextWithInterceptor(async other =>
            await other.Products.Where(p => p.Id == productId).ExecuteDeleteAsync());

        var result = await new ProductService(db).UpdateStoreSettingsAsync(productId,
            new ProductStoreSettingsRequest { IsActive = false }, storeScope: HeadStoreId);

        Assert.Equal(ResultStatus.NotFound, result.Status);
    }

    [Fact]
    public async Task 修改配方時商品剛好被刪除_回傳找不到商品()
    {
        var productId = await CreateStoreProductAsync();   // 原配方：高麗菜 10
        var newIngredientId = await CreateIngredientAsync();
        var product = await GetProductNameAsync(productId);

        // 名稱與高麗菜用量都不變、只新增一項食材。商品已被刪除，因此會被下列其中一道防線擋下：
        // 商品列的樂觀鎖（UPDATE 影響 0 筆），或「配方項目 → 商品」的外鍵（INSERT 失敗），兩者都應回傳 NotFound
        await using var db = CreateContextWithInterceptor(async other =>
            await other.Products.Where(p => p.Id == productId).ExecuteDeleteAsync());

        var result = await new ProductService(db).UpdateAsync(productId, new ProductUpdateRequest
        {
            Name = product,
            Recipe = [new() { IngredientId = Cabbage, Quantity = 10 }, new() { IngredientId = newIngredientId, Quantity = 1 }],
            RowVersion = await GetRowVersionAsync(productId),
        }, storeScope: HeadStoreId);

        Assert.Equal(ResultStatus.NotFound, result.Status);
    }

    [Fact]
    public async Task 刪除食材時剛好被加進配方_回傳衝突且食材保留()
    {
        var ingredientId = await CreateIngredientAsync();
        var productId = await CreateStoreProductAsync();

        // 「沒有配方使用」的檢查已通過、準備刪除時，另一位店長把這個食材加進了配方
        await using var db = CreateContextWithInterceptor(async other =>
        {
            other.RecipeItems.Add(new RecipeItem { ProductId = productId, IngredientId = ingredientId, Quantity = 1 });
            await other.SaveChangesAsync();
        });

        var result = await AsOwner(CreateIngredientsController(db)).Delete(ingredientId);

        Assert.Equal(StatusCodes.Status409Conflict, Assert.IsAssignableFrom<ObjectResult>(result).StatusCode);
        await using var check = fx.CreateContext();
        Assert.True(await check.Ingredients.AnyAsync(i => i.Id == ingredientId));
    }

    [Fact]
    public async Task 刪除食材時剛好被出餐扣了庫存_回傳衝突且食材保留()
    {
        var ingredientId = await CreateIngredientAsync();

        // 刪除前的檢查都通過、準備刪除時，庫存剛好被更新（RowVersion 跟著變），
        // 刪除語句帶有 WHERE RowVersion = 讀取時的值，因此影響 0 筆
        await using var db = CreateContextWithInterceptor(async other =>
            await other.Ingredients.Where(i => i.Id == ingredientId)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Stock, i => i.Stock + 1)), When.BeforeIngredientLock);

        var result = await AsOwner(CreateIngredientsController(db)).Delete(ingredientId);

        Assert.Equal(StatusCodes.Status409Conflict, Assert.IsAssignableFrom<ObjectResult>(result).StatusCode);
        await using var check = fx.CreateContext();
        Assert.True(await check.Ingredients.AnyAsync(i => i.Id == ingredientId));
    }

    [Fact]
    public async Task 兩人同時刪除同一食材_後刪除的回傳404()
    {
        var ingredientId = await CreateIngredientAsync();

        // 準備刪除時，另一位店長已經先刪掉了：結果是「已經不存在」，不該叫使用者重新整理再試
        await using var db = CreateContextWithInterceptor(async other =>
            await other.Ingredients.Where(i => i.Id == ingredientId).ExecuteDeleteAsync(), When.BeforeIngredientLock);

        var result = await AsOwner(CreateIngredientsController(db)).Delete(ingredientId);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task 調整門市設定寫入成功後商品剛好被刪除_回傳找不到商品而不是例外()
    {
        var productId = await CreateStoreProductAsync();

        // 寫入已完成、程式重新讀取商品準備回傳之前，另一位店長把商品刪掉
        await using var db = CreateContextWithInterceptor(async other =>
            await other.Products.Where(p => p.Id == productId).ExecuteDeleteAsync(), When.AfterSave);

        var result = await new ProductService(db).UpdateStoreSettingsAsync(productId,
            new ProductStoreSettingsRequest { Price = 77 }, storeScope: HeadStoreId);

        Assert.Equal(ResultStatus.NotFound, result.Status);
    }

    // ==================== 叫貨單（PR 2-2） ====================

    [Fact]
    public async Task 核准時叫貨單剛好被取消_回傳衝突且維持已取消()
    {
        var order = await CreatePurchaseOrderAsync();

        // 老闆按下核准、準備寫入時，店長剛好把這張單取消了
        await using var db = CreateContextWithInterceptor(async other =>
            await other.PurchaseOrders.Where(o => o.Id == order.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, PurchaseOrderStatus.Cancelled)));

        var result = await new PurchaseOrderService(db, TimeProvider.System)
            .ApproveAsync(order.Id, order.RowVersion, storeScope: null, userId: BossUserId, byOwner: true);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Equal(PurchaseOrderStatus.Cancelled, await GetPurchaseOrderStatusAsync(order.Id));   // 不會變成「已核准」
    }

    [Fact]
    public async Task 修改叫貨單時剛好被核准_回傳衝突且維持已核准()
    {
        var order = await CreatePurchaseOrderAsync();

        // 店長送出修改、準備寫入時，老闆剛好核准了舊內容
        await using var db = CreateContextWithInterceptor(async other =>
            await other.PurchaseOrders.Where(o => o.Id == order.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, PurchaseOrderStatus.Approved)));

        var result = await new PurchaseOrderService(db, TimeProvider.System).UpdateAsync(order.Id,
            new PurchaseOrderUpdateRequest { Lines = [new() { IngredientId = Cabbage, Quantity = 9000 }], RowVersion = order.RowVersion },
            storeScope: HeadStoreId, userId: ManagerUserId, byOwner: false);

        // 若修改成功，老闆核准的就是他沒看過的數量；應該讓店長重新整理，看到「已核准」再決定要不要改
        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Equal(PurchaseOrderStatus.Approved, await GetPurchaseOrderStatusAsync(order.Id));
    }

    [Fact]
    public async Task 建立叫貨單時用到的食材剛好被刪除_回傳輸入錯誤()
    {
        var ingredientId = await CreateIngredientAsync();

        await using var db = CreateContextWithInterceptor(async other =>
            await other.Ingredients.Where(i => i.Id == ingredientId).ExecuteDeleteAsync());

        var result = await new PurchaseOrderService(db, TimeProvider.System).CreateAsync(
            new PurchaseOrderRequest { Lines = [new() { IngredientId = ingredientId, Quantity = 10 }] },
            storeId: HeadStoreId, userId: ManagerUserId, byOwner: false);

        Assert.Equal(ResultStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task 刪除食材時剛好被加進叫貨單_回傳衝突且食材保留()
    {
        var ingredientId = await CreateIngredientAsync();
        var order = await CreatePurchaseOrderAsync();

        // 「沒有叫貨單使用」的檢查已通過、準備刪除時，店長把這個食材加進了叫貨單
        await using var db = CreateContextWithInterceptor(async other =>
        {
            other.PurchaseOrderLines.Add(new PurchaseOrderLine
            {
                PurchaseOrderId = order.Id, IngredientId = ingredientId, OrderedQty = 1, UnitCost = 0,
            });
            await other.SaveChangesAsync();
        });

        var result = await AsOwner(CreateIngredientsController(db)).Delete(ingredientId);

        Assert.Equal(StatusCodes.Status409Conflict, Assert.IsAssignableFrom<ObjectResult>(result).StatusCode);
        await using var check = fx.CreateContext();
        Assert.True(await check.Ingredients.AnyAsync(i => i.Id == ingredientId));
    }

    // ==================== 庫存標準量（PR 2-3b） ====================

    [Fact]
    public async Task 刪除食材時剛好被加進庫存活動_回傳衝突且食材保留()
    {
        var ingredientId = await CreateIngredientAsync();

        // 「沒有庫存活動使用」的檢查已通過、準備刪除時，店長剛好把這個食材加進了庫存活動
        await using var db = CreateContextWithInterceptor(async other =>
        {
            var today = TaipeiCalendar.ToTaipeiDate(DateTime.UtcNow);
            other.StockLevelCampaigns.Add(new StockLevelCampaign
            {
                StoreId = HeadStoreId, Name = "尾牙", StartDate = today, EndDate = today.AddDays(30),
                CreatedByUserId = ManagerUserId, CreatedAt = DateTime.UtcNow,
                Items = [new StockLevelCampaignItem { IngredientId = ingredientId, SafetyStock = 0, MaxStockQty = 100 }],
            });
            await other.SaveChangesAsync();
        });

        try
        {
            var result = await AsOwner(CreateIngredientsController(db)).Delete(ingredientId);

            Assert.Equal(StatusCodes.Status409Conflict, Assert.IsAssignableFrom<ObjectResult>(result).StatusCode);
            await using var check = fx.CreateContext();
            Assert.True(await check.Ingredients.AnyAsync(i => i.Id == ingredientId));
        }
        finally
        {
            // 清掉插隊建立的活動（斷言失敗也要清），不留在共用的測試資料庫
            await using var cleanup = fx.CreateContext();
            await cleanup.StockLevelCampaigns.Where(c => c.Items.Any(i => i.IngredientId == ingredientId)).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task 建立庫存活動時食材剛好被刪除_回傳輸入錯誤而不是500()
    {
        var ingredientId = await CreateIngredientAsync();

        // 食材檢查已通過、準備寫入活動時，另一位店長刪掉了這個食材
        await using var db = CreateContextWithInterceptor(async other =>
            await other.Ingredients.Where(i => i.Id == ingredientId).ExecuteDeleteAsync());

        var result = await new StockLevelService(db, TimeProvider.System)
            .CreateCampaignAsync(CampaignRequest<StockLevelCampaignCreateRequest>(ingredientId), HeadStoreId, ManagerUserId);

        Assert.Equal(ResultStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task 修改庫存活動時活動剛好被刪除_回傳404而不是500()
    {
        var keptId = await CreateIngredientAsync();
        var addedId = await CreateIngredientAsync();
        var campaign = await CreateCampaignAsync(keptId);

        // 版本檢查已通過、準備寫入時，另一位店長刪掉了這個活動：
        // 寫入時可能先撞到「活動的 UPDATE 影響 0 筆」，也可能先撞到「新品項指向不存在的活動」；
        // 兩者都要確認活動已不存在、回 404（與刪除相同），而不是叫使用者重新整理再試
        await using var db = CreateContextWithInterceptor(async other =>
            await other.StockLevelCampaigns.Where(c => c.Id == campaign.Id).ExecuteDeleteAsync());

        var req = CampaignRequest<StockLevelCampaignUpdateRequest>(keptId, addedId);
        req.RowVersion = campaign.RowVersion;
        var result = await new StockLevelService(db, TimeProvider.System).UpdateCampaignAsync(campaign.Id, req, null, BossUserId);

        Assert.Equal(ResultStatus.NotFound, result.Status);
    }

    [Fact]
    public async Task 兩人同時刪除同一個庫存活動_後刪除的回傳404()
    {
        var campaign = await CreateCampaignAsync(await CreateIngredientAsync());

        // 準備刪除時，另一位店長已經先刪掉了：結果是「已經不存在」，不該叫使用者重新整理再試（與刪除食材相同）
        await using var db = CreateContextWithInterceptor(async other =>
            await other.StockLevelCampaigns.Where(c => c.Id == campaign.Id).ExecuteDeleteAsync());

        var result = await new StockLevelService(db, TimeProvider.System)
            .DeleteCampaignAsync(campaign.Id, campaign.RowVersion, null, BossUserId);

        Assert.Equal(ResultStatus.NotFound, result.Status);
    }

    // ==================== 收貨入庫（PR 2-4） ====================

    [Fact]
    public async Task 收貨時剛好有人出餐扣了庫存_兩筆異動都算進去()
    {
        var ingredientId = await CreateIngredientAsync();
        await using (var setup = fx.CreateContext())
            await setup.Ingredients.Where(i => i.Id == ingredientId).ExecuteUpdateAsync(x => x.SetProperty(i => i.Stock, 1000m));
        var order = await CreateApprovedOrderAsync(ingredientId, quantity: 500);

        // 收貨準備加庫存時，廚房剛好出餐用掉 100：
        // 若收貨是「讀出庫存 → 加上實收 → 寫回」，出餐扣掉的 100 會被蓋掉（遺失更新）
        await using var db = CreateContextWithInterceptor(async other =>
            await other.Ingredients.Where(i => i.Id == ingredientId)
                .ExecuteUpdateAsync(x => x.SetProperty(i => i.Stock, i => i.Stock - 100)), When.BeforeStockUpdate);

        var result = await new GoodsReceiptService(db, TimeProvider.System).ReceiveAsync(order.Id, new GoodsReceiptRequest
        {
            RowVersion = order.RowVersion,
            Lines = [new GoodsReceiptLineRequest { IngredientId = ingredientId, AcceptedQty = 500 }],
        }, storeScope: null, ManagerUserId, byOwner: false);

        Assert.Equal(ResultStatus.Success, result.Status);
        await using var check = fx.CreateContext();
        Assert.Equal(1400m, await check.Ingredients.Where(i => i.Id == ingredientId).Select(i => i.Stock).SingleAsync());   // 1000 − 100 ＋ 500
    }

    [Fact]
    public async Task 庫存接近上限時重複送出收貨_回409而不是超過上限()
    {
        // 收貨改成先改庫存、再寫收貨單（PR 2-11）：版本號要在改庫存之前就比對，
        // 否則重複送出的第二次會先撞到「超過上限」（422），使用者以為數量有問題
        var ingredientId = await CreateIngredientAsync();
        await using (var setup = fx.CreateContext())
            await setup.Ingredients.Where(i => i.Id == ingredientId).ExecuteUpdateAsync(x => x.SetProperty(i => i.Stock, 99_999_900m));
        var order = await CreateApprovedOrderAsync(ingredientId, quantity: 100);
        GoodsReceiptRequest Receive50() => new()
        {
            RowVersion = order.RowVersion,
            Lines = [new GoodsReceiptLineRequest { IngredientId = ingredientId, AcceptedQty = 50 }],
        };

        // 連按兩次：兩個請求都通過一開始的版本號比對；第一個在第二個「鎖住叫貨單比對版本號」之前完成
        await using var again = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(fx.ConnectionString)
            .AddInterceptors(new BeforeCommandInterceptor(fx, async first =>
                Assert.Equal(ResultStatus.Success, (await new GoodsReceiptService(first, TimeProvider.System)
                    .ReceiveAsync(order.Id, Receive50(), storeScope: null, ManagerUserId, byOwner: false)).Status),
                sql => sql.Contains("FROM PurchaseOrders WITH (UPDLOCK")))
            .Options);
        var duplicate = await new GoodsReceiptService(again, TimeProvider.System)
            .ReceiveAsync(order.Id, Receive50(), storeScope: null, ManagerUserId, byOwner: false);   // 同一個舊版本號

        Assert.Equal(ResultStatus.Conflict, duplicate.Status);
    }

    /// <summary>直接在資料庫建立一張已核准的叫貨單（總店、店長建立）</summary>
    private async Task<PurchaseOrder> CreateApprovedOrderAsync(int ingredientId, decimal quantity)
    {
        await using var db = fx.CreateContext();
        var order = new PurchaseOrder
        {
            StoreId = HeadStoreId, Status = PurchaseOrderStatus.Approved,
            CreatedByUserId = ManagerUserId, CreatedAt = DateTime.UtcNow, SubmittedAt = DateTime.UtcNow,
            ApprovedByUserId = BossUserId, ApprovedAt = DateTime.UtcNow, ApprovalReason = "測試",
            Lines = [new PurchaseOrderLine { IngredientId = ingredientId, OrderedQty = quantity }],
        };
        db.PurchaseOrders.Add(order);
        await db.SaveChangesAsync();
        return order;
    }

    [Fact]
    public async Task 修改系統設定時鎖住設定那一列_同時進來的其他修改要等它寫完()
    {
        // 準備寫入時，另一條連線試著用同樣的方式（UPDLOCK）讀取設定，而且不等待（LOCK_TIMEOUT 0）：
        // 有鎖住就會立刻失敗（錯誤 1222）。沒有鎖時，兩個修改各自用讀到的舊值寫回，先寫的修改會被蓋掉，
        // 或拼出違反約束的組合（例如 13 期配上被清掉的起始日）
        Microsoft.Data.SqlClient.SqlException? blocked = null;
        await using var db = CreateContextWithInterceptor(async other =>
        {
            try
            {
                await other.Database.ExecuteSqlRawAsync(
                    "SET LOCK_TIMEOUT 0; SELECT Id FROM SystemSettings WITH (UPDLOCK) WHERE Id = 1; SET LOCK_TIMEOUT -1;");
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) { blocked = ex; }
        });
        var controller = AsOwnerWithId(new SettingsController(db, TimeProvider.System));
        decimal original;
        await using (var before = fx.CreateContext())
            original = await before.SystemSettings.Select(s => s.TargetFoodCostPercent).SingleAsync();
        try
        {
            var result = await controller.Update(new SettingsRequest { TargetFoodCostPercent = original == 31m ? 32m : 31m });

            Assert.IsType<OkObjectResult>(result);
            Assert.NotNull(blocked);
            Assert.Equal(1222, blocked!.Number);   // Lock request time out period exceeded
        }
        finally
        {
            await using var ctx = fx.CreateContext();   // 還原成測試開始前的值，而不是寫死的 30
            await ctx.SystemSettings.ExecuteUpdateAsync(x => x.SetProperty(s => s.TargetFoodCostPercent, original));
        }
    }

    [Fact]
    public async Task 出餐時剛好有人登記損耗_兩筆都扣到()
    {
        var productId = await CreateStoreProductAsync();   // 配方：高麗菜 10g
        await SetCabbageStockAsync(99999m);

        // 出餐已讀到庫存、準備寫入時，另一位員工登記了 25g 的損耗（原子更新，食材的版本號會改變）
        await using var db = CreateContextWithInterceptor(async other =>
        {
            var logged = await new WasteService(other, TimeProvider.System).LogAsync(WasteOf(25m), HeadStoreId, ManagerUserId,
                byOwner: false, canSeeCosts: true, canReviewCounts: true);
            Assert.Equal(ResultStatus.Success, logged.Status);
        });
        var result = await new InventoryService(db, TimeProvider.System).ServeAsync(productId, quantity: 1, storeId: HeadStoreId);

        // 出餐遇到版本衝突、重新讀取後重試：損耗沒有被出餐蓋掉
        Assert.Equal(ServeStatus.Success, result.Status);
        Assert.Equal(99999m - 10m - 25m, await GetCabbageStockAsync());
    }

    [Fact]
    public async Task 登記損耗時剛好有人出餐_兩筆都扣到()
    {
        var productId = await CreateStoreProductAsync();
        await SetCabbageStockAsync(99999m);

        // 損耗檢查完庫存、還沒扣庫存時，另一位員工出餐（扣 10g 並提交）
        await using var db = CreateContextWithInterceptor(async other =>
        {
            var served = await new InventoryService(other, TimeProvider.System).ServeAsync(productId, quantity: 1, storeId: HeadStoreId);
            Assert.Equal(ServeStatus.Success, served.Status);
        }, When.BeforeStockUpdate);
        var result = await new WasteService(db, TimeProvider.System).LogAsync(WasteOf(25m), HeadStoreId, ManagerUserId,
            byOwner: false, canSeeCosts: true, canReviewCounts: true);

        // 損耗用「Stock = Stock − 25」的單一 UPDATE：改成讀出再寫回時，會蓋掉出餐扣的 10g
        Assert.Equal(ResultStatus.Success, result.Status);
        Assert.Equal(99999m - 10m - 25m, await GetCabbageStockAsync());
    }

    [Fact]
    public async Task 輸入盤點數量時鎖住盤點單與食材_同時進來的送出確認或出餐要等它寫完()
    {
        // 準備寫入時，另一條連線用同樣的方式（UPDLOCK）讀取這張盤點單、而且不等待：有鎖住就會立刻逾時（1222）。
        // 沒有鎖時，送出（或確認）可能在「輸入數量」寫入之前讀到舊的品項，確認的數字和實際寫入的不一樣。
        // 食材也要鎖住：快照＝庫存 − 實際盤點時間之後的異動，兩個值之間剛好有出餐寫入，快照就會差那一筆
        var (storeId, _) = await TestStores.CreateStoreWithManagerAsync(fx);
        int ingredientId, countId;
        await using (var setup = fx.CreateContext())
        {
            var ingredient = new Ingredient { StoreId = storeId, Name = UniqueName(), Unit = "g", Stock = 100 };
            setup.Ingredients.Add(ingredient);
            await setup.SaveChangesAsync();
            ingredientId = ingredient.Id;
            var started = await new InventoryCountService(setup, TimeProvider.System)
                .StartAsync(new StartInventoryCountRequest(), storeId, ManagerUserId, byOwner: false, canReview: true);
            countId = started.Value!.Id;
        }

        Microsoft.Data.SqlClient.SqlException? blocked = null, blockedIngredient = null;
        await using var db = CreateContextWithInterceptor(async other =>
        {
            try
            {
                await other.Database.ExecuteSqlAsync(   // 參數化：countId 以參數傳入，不是組成 SQL 字串
                    $"SET LOCK_TIMEOUT 0; SELECT Id FROM InventoryCounts WITH (UPDLOCK) WHERE Id = {countId}; SET LOCK_TIMEOUT -1;");
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) { blocked = ex; }
            try
            {
                await other.Database.ExecuteSqlAsync(
                    $"SET LOCK_TIMEOUT 0; SELECT Id FROM Ingredients WITH (UPDLOCK, INDEX(PK_Ingredients)) WHERE Id = {ingredientId}; SET LOCK_TIMEOUT -1;");
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) { blockedIngredient = ex; }
        });
        var result = await new InventoryCountService(db, TimeProvider.System).CountAsync(countId,
            new CountLinesRequest { Lines = [new CountLineRequest { IngredientId = ingredientId, CountedQty = 90 }] }, storeId, ManagerUserId,
            byOwner: false, canReview: true);

        Assert.Equal(ResultStatus.Success, result.Status);
        Assert.Equal(1222, blocked?.Number);             // Lock request time out period exceeded
        Assert.Equal(1222, blockedIngredient?.Number);
    }

    [Fact]
    public async Task 輸入盤點數量時遇到還沒提交的異動紀錄_不等待也不死結()
    {
        // 所有改庫存的操作都「先改食材、再寫紀錄」（InventoryCountTests 驗證），盤點鎖住食材後不會遇到這種列；
        // 這裡刻意造一筆還沒提交的紀錄，確認讀取時不會等待（萬一將來有人改了寫入順序，也不會死結，只是快照不含它）。
        // EF Core 建立資料庫時會開啟 READ_COMMITTED_SNAPSHOT（開發與測試資料庫實測 is_read_committed_snapshot_on = 1），
        // 一般讀取本來就不等待；READPAST 是給沒有開啟的資料庫的保護，拿掉它這個測試也會通過（PR 2-11 突變測試記錄）
        var (storeId, _) = await TestStores.CreateStoreWithManagerAsync(fx);
        int ingredientId, countId;
        await using (var setup = fx.CreateContext())
        {
            var ingredient = new Ingredient { StoreId = storeId, Name = UniqueName(), Unit = "g", Stock = 100 };
            setup.Ingredients.Add(ingredient);
            await setup.SaveChangesAsync();
            ingredientId = ingredient.Id;
            countId = (await new InventoryCountService(setup, TimeProvider.System)
                .StartAsync(new StartInventoryCountRequest(), storeId, ManagerUserId, byOwner: false, canReview: true)).Value!.Id;
        }

        await using var other = fx.CreateContext();
        await using var pending = await other.Database.BeginTransactionAsync();
        other.StockLogs.Add(new StockLog
        {
            IngredientId = ingredientId, Change = -30, Type = StockLogType.Adjust, Reason = "做到一半的異動", CreatedAt = DateTime.UtcNow.AddMinutes(1),
        });
        await other.SaveChangesAsync();

        await using var db = fx.CreateContext();
        db.Database.SetCommandTimeout(5);   // 會等待的話，5 秒後逾時、測試失敗（而不是卡住）
        var result = await new InventoryCountService(db, TimeProvider.System).CountAsync(countId,
            new CountLinesRequest { Lines = [new CountLineRequest { IngredientId = ingredientId, CountedQty = 90 }] }, storeId, ManagerUserId,
            byOwner: false, canReview: true);
        await pending.RollbackAsync();

        Assert.Equal(ResultStatus.Success, result.Status);
        await using var check = fx.CreateContext();
        Assert.Equal(100m, (await check.InventoryCountLines.SingleAsync(l => l.InventoryCountId == countId)).SystemQty);
    }

    private static WasteRequest WasteOf(decimal quantity) => new()
    {
        Lines = [new WasteLineRequest { IngredientId = Cabbage, Quantity = quantity, Reason = nameof(WasteReason.Expired) }],
    };

    // ---------- 測試輔助 ----------

    private const int BossUserId = 1;      // 種子帳號 boss
    private const int ManagerUserId = 2;   // 種子帳號 manager1（總店店長）

    private static IngredientsController CreateIngredientsController(AppDbContext db) =>
        new(db, new StockLevelService(db, TimeProvider.System), TimeProvider.System);

    private static T CampaignRequest<T>(params int[] ingredientIds) where T : StockLevelCampaignContent, new()
    {
        var today = TaipeiCalendar.ToTaipeiDate(DateTime.UtcNow);
        return new T
        {
            Name = "尾牙", StartDate = today, EndDate = today.AddDays(30),
            Items = ingredientIds.Select(id => new StockLevelCampaignItemRequest { IngredientId = id, SafetyStock = 0, MaxStockQty = 100 }).ToList(),
        };
    }

    /// <summary>直接在資料庫建立一個未來的庫存活動（每次都用新的食材，不和其他測試的期間重疊）</summary>
    private async Task<StockLevelCampaign> CreateCampaignAsync(int ingredientId)
    {
        await using var db = fx.CreateContext();
        var today = TaipeiCalendar.ToTaipeiDate(DateTime.UtcNow);
        var campaign = new StockLevelCampaign
        {
            StoreId = HeadStoreId, Name = "尾牙", StartDate = today.AddDays(100), EndDate = today.AddDays(130),
            CreatedByUserId = ManagerUserId, CreatedAt = DateTime.UtcNow,
            Items = [new StockLevelCampaignItem { IngredientId = ingredientId, SafetyStock = 0, MaxStockQty = 100 }],
        };
        db.StockLevelCampaigns.Add(campaign);
        await db.SaveChangesAsync();
        return campaign;
    }

    /// <summary>以總店店長身分建立一張待核准的叫貨單（高麗菜 3000g）</summary>
    private async Task<PurchaseOrder> CreatePurchaseOrderAsync()
    {
        await using var db = fx.CreateContext();
        var result = await new PurchaseOrderService(db, TimeProvider.System).CreateAsync(
            new PurchaseOrderRequest { Lines = [new() { IngredientId = Cabbage, Quantity = 3000 }] },
            storeId: HeadStoreId, userId: ManagerUserId, byOwner: false);
        return result.Value!;
    }

    private async Task<PurchaseOrderStatus> GetPurchaseOrderStatusAsync(int orderId)
    {
        await using var db = fx.CreateContext();
        return await db.PurchaseOrders.Where(o => o.Id == orderId).Select(o => o.Status).SingleAsync();
    }

    /// <summary>
    /// 讓直接建立的 Controller 以「老闆」身分執行。
    /// RequestServices 使用 API 的 DI 容器：Controller 的 Problem() 需要從中取得 ProblemDetailsFactory
    /// </summary>
    private T AsOwner<T>(T controller) where T : ControllerBase
    {
        var identity = new ClaimsIdentity([new Claim(AppClaims.Role, Roles.Owner)], "Test", AppClaims.Username, AppClaims.Role);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity), RequestServices = api.Services },
        };
        return controller;
    }

    /// <summary>同上，但 Token 也帶使用者 Id（會記錄「誰改的」的 Controller 需要，例如系統設定）</summary>
    private T AsOwnerWithId<T>(T controller) where T : ControllerBase
    {
        var identity = new ClaimsIdentity(
            [new Claim(AppClaims.Role, Roles.Owner), new Claim(AppClaims.UserId, BossUserId.ToString())], "Test", AppClaims.Username, AppClaims.Role);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity), RequestServices = api.Services },
        };
        return controller;
    }

    private async Task<string> GetProductNameAsync(int productId)
    {
        await using var db = fx.CreateContext();
        return await db.Products.Where(p => p.Id == productId).Select(p => p.Name).SingleAsync();
    }

    /// <summary>修改商品的請求：帶上目前的版本號（樂觀鎖），配方中每項用量為 1</summary>
    private async Task<ProductUpdateRequest> NewUpdateAsync(int productId, string name, params int[] ingredientIds) => new()
    {
        Name = name,
        Recipe = ingredientIds.Select(id => new RecipeItemRequest { IngredientId = id, Quantity = 1 }).ToList(),
        RowVersion = await GetRowVersionAsync(productId),
    };

    private async Task<byte[]> GetRowVersionAsync(int productId)
    {
        await using var db = fx.CreateContext();
        return await db.Products.Where(p => p.Id == productId).Select(p => p.RowVersion).SingleAsync();
    }

    /// <summary>在總店建立一個沒有被任何配方使用的食材（可以被刪除）</summary>
    private async Task<int> CreateIngredientAsync()
    {
        await using var db = fx.CreateContext();
        var ingredient = new Ingredient { StoreId = HeadStoreId, Name = UniqueName(), Unit = "g" };
        db.Ingredients.Add(ingredient);
        await db.SaveChangesAsync();
        return ingredient.Id;
    }

    /// <summary>另一位使用者的操作要插在什麼時間點</summary>
    private enum When
    {
        BeforeSave,   // SaveChanges 送出 SQL 之前：模擬「檢查通過後、寫入之前」被搶先
        AfterSave,    // SaveChanges 完成之後：模擬「寫入成功後、重新讀取之前」被改掉
        BeforeStockUpdate,   // 改庫存的 UPDATE（ExecuteUpdate）送出之前：模擬「檢查庫存之後、扣庫存之前」被搶先
        BeforeIngredientLock,   // 鎖住食材（SELECT … WITH (UPDLOCK)）之前：刪除食材先鎖食材再寫入（PR 2-11），
                                // 在 SaveChanges 插隊太晚，插隊的操作會等這個鎖
    }

    /// <summary>
    /// 在第一個「UPDATE 食材庫存」的命令送出之前插隊一次（PR 2-11：收貨、損耗改成先改庫存、再寫紀錄，
    /// 改庫存發生在 SaveChanges 之前，SaveChanges 的攔截點已經太晚）
    /// </summary>
    private sealed class BeforeStockUpdateInterceptor(DatabaseFixture fx, Func<AppDbContext, Task> otherUserAction)
        : BeforeCommandInterceptor(fx, otherUserAction, sql => sql.Contains("[Ingredients]")
            && sql.TrimStart().StartsWith("UPDATE", StringComparison.Ordinal) && sql.Contains("[Stock]"));

    /// <summary>在第一個符合條件的 SQL 命令送出之前插隊一次（查詢與非查詢命令都算）</summary>
    private class BeforeCommandInterceptor(DatabaseFixture fx, Func<AppDbContext, Task> otherUserAction, Func<string, bool> match)
        : DbCommandInterceptor
    {
        private bool _done;

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            System.Data.Common.DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await RunIfMatchAsync(command.CommandText);
            return result;
        }

        public override async ValueTask<InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command, CommandEventData eventData, InterceptionResult<System.Data.Common.DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            await RunIfMatchAsync(command.CommandText);
            return result;
        }

        private async Task RunIfMatchAsync(string sql)
        {
            if (_done || !match(sql)) return;
            _done = true;
            await using var other = fx.CreateContext();
            await otherUserAction(other);
        }
    }

    /// <summary>
    /// 在第一次 SaveChanges 的指定時間點，執行一次 <paramref name="otherUserAction"/>（使用獨立的 DbContext 與連線）
    /// </summary>
    private sealed class OtherUserInterceptor(DatabaseFixture fx, Func<AppDbContext, Task> otherUserAction, When when)
        : SaveChangesInterceptor
    {
        private bool _done;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (when == When.BeforeSave) await RunOnceAsync();
            return result;
        }

        public override async ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (when == When.AfterSave) await RunOnceAsync();
            return result;
        }

        private async Task RunOnceAsync()
        {
            if (_done) return;
            _done = true;   // 只插隊一次，避免重試迴圈每一輪都被干擾
            await using var other = fx.CreateContext();
            await otherUserAction(other);
        }
    }

    private AppDbContext CreateContextWithInterceptor(Func<AppDbContext, Task> otherUserAction, When when = When.BeforeSave) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(fx.ConnectionString)
            .AddInterceptors(when switch
            {
                When.BeforeStockUpdate => new BeforeStockUpdateInterceptor(fx, otherUserAction),
                When.BeforeIngredientLock => new BeforeCommandInterceptor(fx, otherUserAction, sql => sql.Contains("FROM Ingredients WITH (UPDLOCK")),
                _ => (Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor)new OtherUserInterceptor(fx, otherUserAction, when),
            })
            .Options);

    private static string UniqueName() => $"競態測試-{Guid.NewGuid():N}"[..20];

    private static ProductRequest NewRequest(string name) => new()
    {
        Name = name,
        Price = 50,
        Recipe = [new RecipeItemRequest { IngredientId = Cabbage, Quantity = 10 }],
    };

    /// <summary>以總店店長身分建立一個店限定商品（沒有出餐紀錄）</summary>
    private async Task<int> CreateStoreProductAsync()
    {
        await using var db = fx.CreateContext();
        var result = await new ProductService(db).CreateAsync(NewRequest(UniqueName()), storeScope: HeadStoreId);
        return result.Value!.Id;
    }

    private async Task SetCabbageStockAsync(decimal stock)
    {
        await using var db = fx.CreateContext();
        await db.Ingredients.Where(i => i.Id == Cabbage).ExecuteUpdateAsync(s => s.SetProperty(i => i.Stock, stock));
    }

    private async Task<decimal> GetCabbageStockAsync()
    {
        await using var db = fx.CreateContext();
        return await db.Ingredients.Where(i => i.Id == Cabbage).Select(i => i.Stock).SingleAsync();
    }
}
