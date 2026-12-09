using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace InventoryApi.Data;

/// <summary>
/// 以「門市」為單位的鎖：同一家門市的特定操作依序執行，不同門市互不影響。
/// </summary>
/// <remarks>
/// 使用情境：檢查的對象不是單一資料列，而是「一群資料列的加總或關係」，樂觀鎖與唯一索引都擋不住。
/// - 每週累計上限：兩張單同時建立，都讀到相同的累計，兩張都被判定為店長可核准
/// - 活動期間不重疊：兩條規則同時建立，都檢查不到對方，兩條都寫入
///
/// 做法：開啟交易，用 SQL Server 的 sp_getapplock 取得「這家門市＋這種操作」的排他鎖；
/// 鎖綁在交易上，提交或回滾（包含發生例外時 Dispose）都會自動釋放，不會忘記解鎖。
/// 只鎖同一家門市的同一種操作，其他門市、其他操作不受影響，等待時間通常只有幾毫秒。
/// </remarks>
public static class StoreLock
{
    /// <summary>
    /// 核准相關的操作共用這一把鎖：店長送單（計算本週累計、判斷核准層級）與老闆增改刪核准規則。
    /// 共用同一把鎖，判斷時讀到的規則就不會是「正在被修改或刪除」的舊內容
    /// </summary>
    public const string ApprovalOperation = "approval";

    /// <summary>庫存活動的新增與修改（PR 2-3b）：檢查「同一項食材的活動期間不重疊」→ 寫入，必須依序執行</summary>
    public const string StockLevelOperation = "stock-level";

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    /// <summary>開啟交易並鎖住指定門市；呼叫端在寫入後 CommitAsync，失敗時直接 Dispose（自動回滾、解鎖）</summary>
    /// <param name="operation">操作名稱，例如 "purchase-order-approval"；不同操作使用不同的鎖</param>
    /// <param name="timeout">最多等多久（預設 10 秒）；等不到時丟出 <see cref="StoreBusyException"/></param>
    public static async Task<IDbContextTransaction> BeginAsync(AppDbContext db, string operation, IEnumerable<int> storeIds,
        TimeSpan? timeout = null)
    {
        var transaction = await db.Database.BeginTransactionAsync();
        try
        {
            // 固定由小到大加鎖：兩個請求同時鎖多家門市時，順序一致才不會互相等待對方而死結
            foreach (var storeId in storeIds.Distinct().Order())
                await AcquireAsync(db, $"{operation}:store:{storeId}", timeout ?? DefaultTimeout);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    private static async Task AcquireAsync(AppDbContext db, string resource, TimeSpan timeout)
    {
        // sp_getapplock 的回傳值：0、1 代表取得；負數代表逾時、死結或錯誤
        // 所有值都以參數傳入，SQL 字串本身是固定的，不會有 SQL Injection 的風險
        var result = new SqlParameter("@result", SqlDbType.Int) { Direction = ParameterDirection.Output };
        await db.Database.ExecuteSqlRawAsync(
            "EXEC @result = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', " +
            "@LockOwner = 'Transaction', @LockTimeout = @timeout",
            result, new SqlParameter("@resource", resource), new SqlParameter("@timeout", (int)timeout.TotalMilliseconds));

        if ((int)result.Value < 0)
            throw new StoreBusyException("同一家門市正在處理其他相同的操作，請稍後再試");
    }
}

/// <summary>等不到門市鎖（同一家門市的同一種操作正在進行，而且太久沒結束）；API 會轉成 503，請使用者稍後再試</summary>
public class StoreBusyException(string message) : Exception(message);
