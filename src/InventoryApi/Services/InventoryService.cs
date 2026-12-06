using InventoryApi.Data;
using InventoryApi.Models;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Services;

/// <summary>出餐結果的狀態</summary>
public enum ServeStatus { Success, ProductNotFound, InsufficientStock, Conflict }

/// <summary>庫存不足的明細：哪個食材、需要多少、目前有多少</summary>
/// <param name="Available">目前的庫存；盲盤（PR 2-11）時，不能檢視盤點差異的人收到 null（由 ServeController 隱藏）</param>
public record Shortage(int IngredientId, string Name, decimal Required, decimal? Available);

/// <summary>出餐結果；庫存不足時附上所有不足項目</summary>
public record ServeResult(ServeStatus Status, List<Shortage>? Shortages = null);

/// <summary>庫存相關的業務邏輯（對應 Spring Boot 版的 InventoryService）</summary>
public class InventoryService(AppDbContext db, TimeProvider clock)
{
    private const int MaxRetries = 3;   // 樂觀鎖衝突時最多重試次數

    /// <summary>出餐：依配方扣除所有食材；任一不足則整筆不扣</summary>
    /// <param name="storeId">
    /// 可出餐的門市範圍：null＝不限（老闆），數字＝只能出該門市的商品。
    /// 刻意設為必填參數而非預設 null，呼叫端必須明確決定權限範圍，不會因為漏傳而變成「不限門市」。
    /// </param>
    public async Task<ServeResult> ServeAsync(int productId, int quantity, int? storeId)
    {
        for (var attempt = 1; ; attempt++)
        {
            // 一次載入商品、配方與對應的食材（Include 相當於 JPA 的 JOIN FETCH）
            var product = await db.Products
                .Include(p => p.Recipe)
                .ThenInclude(r => r.Ingredient)
                .FirstOrDefaultAsync(p => p.Id == productId && p.IsActive
                                          && (storeId == null || p.StoreId == storeId));

            // 商品不存在、已下架，或屬於其他門市：都回傳「找不到」，不透露其他門市有哪些商品
            if (product is null)
                return new ServeResult(ServeStatus.ProductNotFound);

            // 先檢查全部食材，收集「所有」不足項目，而不是遇到第一個就停
            var shortages = product.Recipe
                .Where(r => r.Ingredient!.Stock < r.Quantity * quantity)
                .Select(r => new Shortage(
                    r.IngredientId, r.Ingredient!.Name, r.Quantity * quantity, r.Ingredient!.Stock))
                .ToList();

            if (shortages.Count > 0)
                return new ServeResult(ServeStatus.InsufficientStock, shortages);

            // 出餐時間透過 TimeProvider 取得（與收貨相同）：報表依台灣日期把出餐與進貨放在同一天比較，兩邊的時間來源要一致
            var now = clock.GetUtcNow().UtcDateTime;

            // 全部足夠才開始扣，並為每一項寫一筆庫存異動紀錄
            foreach (var item in product.Recipe)
            {
                var used = item.Quantity * quantity;
                item.Ingredient!.Stock -= used;
                db.StockLogs.Add(new StockLog
                {
                    IngredientId = item.IngredientId,
                    Change = -used,
                    UnitCost = item.Ingredient.UnitCost,   // 當時的單價（PR 2-5，食材消耗報表用）
                    CreatedAt = now,
                    Reason = $"出餐：{product.Name} x{quantity}"
                });
            }

            // 出餐紀錄：和扣庫存在同一個交易裡，不會出現「庫存扣了但沒有出餐紀錄」的情況。
            // 衝突重試時 ChangeTracker.Clear() 會一併清掉這筆，下一輪重新加入，不會重複寫入
            db.ServeRecords.Add(new ServeRecord
            {
                StoreId = product.StoreId,
                ProductId = product.Id,
                Quantity = quantity,
                // 出餐當時的售價與每份成本（PR 2-5）：之後改價或食材漲價，過去的營業額與成本率不會跟著變
                UnitPrice = product.Price,
                UnitCost = product.Recipe.Sum(r => r.Quantity * r.Ingredient!.UnitCost),
                CreatedAt = now,
            });

            try
            {
                // 單次 SaveChanges 會包在同一個資料庫交易裡：全部成功，或全部回滾。
                // 作用等同 Spring Boot 的 @Transactional
                await db.SaveChangesAsync();
                return new ServeResult(ServeStatus.Success);
            }
            catch (DbUpdateConcurrencyException)
            {
                // 讀取之後有人改了其中某個食材的庫存（RowVersion 不符），交易已整筆回滾
                if (attempt >= MaxRetries)
                    return new ServeResult(ServeStatus.Conflict);

                // 清掉這次讀到的舊資料，下一輪重新讀取最新庫存再判斷一次
                db.ChangeTracker.Clear();
            }
            catch (DbUpdateException ex) when (ex.IsViolationOf(AppDbContext.FkServeRecordProduct))
            {
                // 讀到商品之後、寫入之前，商品剛好被刪除：出餐紀錄的外鍵擋下寫入，整筆交易回滾（庫存也沒扣）。
                // 對使用者來說就是「商品不存在」，回 404 而不是 500。
                // 注意這個 catch 必須放在 DbUpdateConcurrencyException 之後，因為後者是它的子類別
                return new ServeResult(ServeStatus.ProductNotFound);
            }
        }
    }
}