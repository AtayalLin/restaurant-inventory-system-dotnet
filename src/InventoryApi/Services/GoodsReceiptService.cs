using System.Globalization;
using InventoryApi.Data;
using InventoryApi.Dtos;
using InventoryApi.Models;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Services;

/// <summary>
/// 收貨入庫（PR 2-4，設計文件 3.3）：可以分好幾次收貨，每次產生一張收貨單。
/// </summary>
/// <remarks>
/// 分工：
/// - 「能不能收貨」「最多收多少」「收貨後變成什麼狀態」的規則在 PurchaseOrder 的方法裡（可以單元測試）
/// - 這裡負責：門市範圍、品項驗證、超收檢查、在同一個交易中寫入收貨單／叫貨單／庫存／異動紀錄
/// 角色限制（員工、店長可以收貨）由 Controller 負責；「老闆能不能收貨」依系統設定，在這裡判斷。
/// storeScope 的意義與其他 Service 相同：null＝老闆（不限門市），數字＝只能存取該門市。
/// </remarks>
public class GoodsReceiptService(AppDbContext db, TimeProvider clock)
{
    private const string ConcurrentEditMessage = "叫貨單剛被其他人修改（可能已經有人收貨），請重新整理後再試";

    // 已收數量與庫存欄位 decimal(10,2) 可以記錄的最大值
    private const decimal MaxQuantity = 99_999_999.99m;

    /// <summary>
    /// 收貨：實收的量入庫、計入叫貨單的已收數量；拒收的量只記錄，不入庫也不算已收（供應商可以補送）。
    /// </summary>
    /// <param name="byOwner">老闆收貨：只有系統設定「老闆可以建單」開啟時允許（小餐廳的老闆叫貨也收貨）</param>
    public async Task<ServiceResult<GoodsReceiptResponse>> ReceiveAsync(int orderId, GoodsReceiptRequest req,
        int? storeScope, int userId, bool byOwner)
    {
        var order = await Visible(storeScope).Include(o => o.Lines).ThenInclude(l => l.Ingredient)
            .FirstOrDefaultAsync(o => o.Id == orderId);
        if (order is null)
            return Fail(ResultStatus.NotFound);

        // 大型連鎖模式：總部不參與日常採購，叫貨與收貨都由門市處理
        if (byOwner && !await OwnerTakesPartInPurchasingAsync())
            return Fail(ResultStatus.Forbidden, "系統設定為「老闆不參與日常叫貨」，收貨請由門市人員處理");

        // 先檢查狀態再比對版本（與修改、核准相同的順序）：拿著舊畫面收一張已結案的單，
        // 告訴使用者「已結案不能收貨」比「被別人改過、請重新整理」更有幫助
        if (order.CheckCanReceive() is { } stateError)
            return Fail(ResultStatus.Conflict, stateError);
        // 版本號：使用者確認收貨時看到的叫貨單，必須是最新的（連按兩次時，第二次在這裡或寫入時被擋下）
        if (!order.RowVersion.SequenceEqual(req.RowVersion!))
            return Fail(ResultStatus.Conflict, ConcurrentEditMessage);

        var orderLines = order.Lines.ToDictionary(l => l.IngredientId);
        if (req.Lines.Any(l => !orderLines.ContainsKey(l.IngredientId!.Value)))
            return Fail(ResultStatus.Invalid, "收貨品項中有不在這張叫貨單上的食材");

        // 超收：每一項累計實收不可超過 叫貨數量 ×（1 ＋ 容差%）。列出所有超過的品項，現場一次就能看到要調整哪些
        var overReceived = req.Lines
            .Select(l => (Line: orderLines[l.IngredientId!.Value], Accepted: l.AcceptedQty!.Value))
            .Where(x => x.Line.ReceivedQty + x.Accepted > order.MaxReceivableQty(x.Line))
            .Select(x => string.Create(CultureInfo.InvariantCulture,
                $"{x.Line.Ingredient!.Name} 叫貨 {x.Line.OrderedQty:0.##}{x.Line.Ingredient.Unit}、已收 {x.Line.ReceivedQty:0.##}，" +
                $"這次收 {x.Accepted:0.##} 會超過上限 {order.MaxReceivableQty(x.Line):0.##}（超收容差 {order.OverReceiptTolerancePercent:0.##}%）"))
            .ToList();
        if (overReceived.Count > 0)
            return Fail(ResultStatus.Unprocessable, "以下品項超過可收數量：" + string.Join("；", overReceived));

        // 已收數量與庫存都是 decimal(10,2)：容差 100% 時累計實收可以到叫貨量的 2 倍，可能超過欄位上限而變成 500
        var tooLarge = req.Lines
            .Where(l => orderLines[l.IngredientId!.Value].ReceivedQty + l.AcceptedQty > MaxQuantity ||
                        orderLines[l.IngredientId!.Value].Ingredient!.Stock + l.AcceptedQty > MaxQuantity)
            .Select(l => orderLines[l.IngredientId!.Value].Ingredient!.Name)
            .ToList();
        if (tooLarge.Count > 0)
            return Fail(ResultStatus.Unprocessable, string.Create(CultureInfo.InvariantCulture,
                $"以下品項的已收數量或庫存會超過系統上限 {MaxQuantity:#,0.##}：{string.Join("、", tooLarge)}"));

        var now = clock.GetUtcNow().UtcDateTime;
        var receipt = new GoodsReceipt
        {
            PurchaseOrderId = order.Id,
            StoreId = order.StoreId,
            ReceivedByUserId = userId,
            ReceivedAt = now,
            Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim(),
            // 下單者＝建立或最後修改（重新送出）這張單的人：兩者都決定了「要叫什麼、叫多少」
            ReceivedByOrderer = order.CreatedByUserId == userId || order.UpdatedByUserId == userId,
            Lines = req.Lines.Select(l => new GoodsReceiptLine
            {
                IngredientId = l.IngredientId!.Value,
                AcceptedQty = l.AcceptedQty!.Value,
                RejectedQty = l.RejectedQty,
                RejectReason = l.RejectedQty > 0 ? l.RejectReason!.Trim() : null,
            }).ToList(),
        };
        db.GoodsReceipts.Add(receipt);

        foreach (var line in receipt.Lines.Where(l => l.AcceptedQty > 0))
        {
            orderLines[line.IngredientId].ReceivedQty += line.AcceptedQty;
            db.StockLogs.Add(new StockLog
            {
                IngredientId = line.IngredientId,
                Change = line.AcceptedQty,
                Reason = $"進貨：叫貨單 #{order.Id}",
                Type = StockLogType.Receive,
                UnitCost = orderLines[line.IngredientId].UnitCost,   // 叫貨單上的單價（PR 2-5，報表用）
                GoodsReceipt = receipt,
                CreatedAt = now,
            });
        }
        order.RefreshReceiptStatus();

        // 樂觀鎖：以使用者看到的版本比對；並強制更新叫貨單這一列，
        // 即使狀態沒變（例如整批拒收、或第二次部分到貨），版本號也會前進，重複送出的請求一定會被擋下
        db.Entry(order).Property(o => o.RowVersion).OriginalValue = req.RowVersion!;
        db.Entry(order).Property(o => o.Status).IsModified = true;

        await using var transaction = await db.Database.BeginTransactionAsync();
        // 先鎖住叫貨單並比對版本號：庫存要先改（見下面），重複送出的請求若等到 SaveChanges 才被樂觀鎖擋下，
        // 庫存接近上限時會先得到「超過上限」的 422，而不是應有的 409。同一張單的兩筆收貨也因此依序執行
        var currentVersion = await db.Database.SqlQuery<byte[]>(
            $"SELECT RowVersion AS Value FROM PurchaseOrders WITH (UPDLOCK, ROWLOCK) WHERE Id = {order.Id}").SingleAsync();
        if (!currentVersion.SequenceEqual(req.RowVersion!))
            return Fail(ResultStatus.Conflict, ConcurrentEditMessage);
        // 庫存以單一 UPDATE 原子地加上去（Stock = Stock + 實收），而不是「讀出 → 相加 → 寫回」：
        // 收貨的同時廚房可能正在出餐扣庫存，讀出再寫回會把對方扣掉的量蓋掉（RaceConditionTests 重現過）。
        // 與下面的寫入在同一個交易中：任何一步失敗，收貨單、已收數量、庫存全部一起回滾
        // - 先改庫存、再寫收貨單與異動紀錄（PR 2-11，所有改庫存的操作都一樣）：盤點取快照時鎖住食材，
        //   被擋住的操作一定還沒寫紀錄，之後寫的紀錄 Id 也一定比快照看到的大（InventoryCountTests 驗證順序）。
        //   之後的版本號檢查失敗（重複送出）時，整個交易回滾，庫存的更新也一起取消
        // - 依食材 Id 由小到大更新（與出餐相同的加鎖順序）：兩筆收貨各自依前端送來的順序更新，
        //   一個鎖了 A 等 B、另一個鎖了 B 等 A，就會死結
        // - 上限條件寫在 UPDATE 裡：前面的檢查讀的是載入時的庫存，同時有別的收貨入庫時可能已經過期；
        //   這裡影響 0 筆代表加上去會超過欄位上限，整筆收貨回滾
        foreach (var line in receipt.Lines.Where(l => l.AcceptedQty > 0).OrderBy(l => l.IngredientId))
        {
            var updated = await db.Ingredients
                .Where(i => i.Id == line.IngredientId && i.Stock <= MaxQuantity - line.AcceptedQty)
                .ExecuteUpdateAsync(x => x.SetProperty(i => i.Stock, i => i.Stock + line.AcceptedQty));
            if (updated == 0)
                return Fail(ResultStatus.Unprocessable, string.Create(CultureInfo.InvariantCulture,
                    $"{orderLines[line.IngredientId].Ingredient!.Name} 的庫存會超過系統上限 {MaxQuantity:#,0.##}"));
        }
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Fail(ResultStatus.Conflict, ConcurrentEditMessage);   // 交易在離開時自動回滾（庫存的更新也一起取消）
        }
        await transaction.CommitAsync();

        // 版本號用這次寫入後的值：SaveChanges 時 EF Core 已把資料庫產生的新 rowversion 填回 order。
        // 不能在提交後再查一次：期間若有別人收了一批，會拿到對方寫入後的版本，
        // 使用者拿著它就能在「沒看到那批貨」的情況下再收一次，版本號的保護就失效了
        var saved = await LoadReceiptsAsync(r => r.Id == receipt.Id);
        return ServiceResult<GoodsReceiptResponse>.Ok(GoodsReceiptResponse.From(saved.Single(), order.Status, order.RowVersion));
    }

    /// <summary>列出一張叫貨單的收貨紀錄（依收貨時間）；叫貨單不存在或屬於他店時回傳 null</summary>
    public async Task<List<GoodsReceiptResponse>?> GetReceiptsAsync(int orderId, int? storeScope)
    {
        var order = await Visible(storeScope).AsNoTracking()
            .Select(o => new { o.Id, o.Status, o.RowVersion })
            .FirstOrDefaultAsync(o => o.Id == orderId);
        if (order is null)
            return null;

        var receipts = await LoadReceiptsAsync(r => r.PurchaseOrderId == orderId);
        return receipts.Select(r => GoodsReceiptResponse.From(r, order.Status, order.RowVersion)).ToList();
    }

    // ---------- 內部方法 ----------

    private static ServiceResult<GoodsReceiptResponse> Fail(ResultStatus status, string? error = null) =>
        ServiceResult<GoodsReceiptResponse>.Fail(status, error);

    private Task<List<GoodsReceipt>> LoadReceiptsAsync(System.Linq.Expressions.Expression<Func<GoodsReceipt, bool>> filter) =>
        db.GoodsReceipts.AsNoTracking()
            .Include(r => r.ReceivedBy)
            .Include(r => r.Lines).ThenInclude(l => l.Ingredient)
            .Where(filter)
            .OrderBy(r => r.ReceivedAt).ThenBy(r => r.Id)
            .ToListAsync();

    /// <summary>系統設定「老闆可以建單」：開啟＝老闆參與日常叫貨（小餐廳），也可以收貨。設定遺失時採用預設值</summary>
    private async Task<bool> OwnerTakesPartInPurchasingAsync() =>
        (await db.GetSystemSettingAsync()).OwnerCanCreatePurchaseOrders;

    private IQueryable<PurchaseOrder> Visible(int? storeScope) =>
        storeScope is null ? db.PurchaseOrders : db.PurchaseOrders.Where(o => o.StoreId == storeScope);
}
