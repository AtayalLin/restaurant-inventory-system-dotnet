using System.Globalization;
using InventoryApi.Data;
using InventoryApi.Dtos;
using InventoryApi.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace InventoryApi.Services;

/// <summary>
/// 核准規則的管理（PR 2-3）：老闆新增（可一次套用多家門市）、修改、刪除；店長唯讀自己門市的規則。
/// </summary>
/// <remarks>
/// 規則本身的判斷邏輯在 ApprovalPolicyEvaluator；這裡負責「規則之間不能衝突」：
/// - 每家門市最多一條平常規則（資料庫的篩選唯一索引也會擋）
/// - 同一門市的活動期間不可重疊，否則同一天會有兩條活動規則，無法判斷要套用哪一條
/// 角色限制（只有老闆能修改）由 Controller 的 [Authorize(Roles)] 負責。
/// </remarks>
public class ApprovalPolicyService(AppDbContext db, TimeProvider clock)
{
    /// <summary>列出可見的規則（老闆看全部，店長看自己門市），依門市、開始日期排序，平常規則在前</summary>
    public Task<List<StoreApprovalPolicy>> GetAllAsync(int? storeScope) =>
        (storeScope is null ? db.ApprovalPolicies : db.ApprovalPolicies.Where(p => p.StoreId == storeScope))
            .AsNoTracking()
            .OrderBy(p => p.StoreId).ThenBy(p => p.StartDate).ThenBy(p => p.Id)
            .ToListAsync();

    /// <summary>
    /// 新增規則：每家門市各建一筆。任一門市有衝突時，整批都不建立（全部成功或全部失敗），
    /// 避免老闆以為全部設定好了，其實有幾家店沒有套用
    /// </summary>
    public async Task<ServiceResult<List<StoreApprovalPolicy>>> CreateAsync(ApprovalPolicyCreateRequest req, int userId)
    {
        var existingStores = await db.Stores.Where(s => req.StoreIds.Contains(s.Id)).Select(s => s.Id).ToListAsync();
        if (existingStores.Count != req.StoreIds.Count)
            return ServiceResult<List<StoreApprovalPolicy>>.Fail(ResultStatus.Invalid, "門市清單中有不存在的門市");

        var policies = req.StoreIds.Select(storeId =>
        {
            var policy = new StoreApprovalPolicy { StoreId = storeId, CreatedByUserId = userId, CreatedAt = Now };
            req.ApplyTo(policy);
            return policy;
        }).ToList();

        // 門市鎖包住「檢查衝突 → 寫入」：否則同時送出的兩條重疊規則都檢查不到對方，兩條都會寫入
        var (transaction, busy) = await LockStoresAsync<List<StoreApprovalPolicy>>(req.StoreIds);
        if (busy is not null)
            return busy;
        await using var _ = transaction;

        // 先檢查所有門市，收集「全部」衝突再回報，老闆一次就能看到要調整哪些店
        var conflicts = new List<string>();
        foreach (var policy in policies)
        {
            if (await FindConflictAsync(policy) is { } conflict)
                conflicts.Add(conflict);
        }
        if (conflicts.Count > 0)
            return ServiceResult<List<StoreApprovalPolicy>>.Fail(ResultStatus.Conflict, string.Join("；", conflicts));

        db.ApprovalPolicies.AddRange(policies);
        if (await TrySaveAsync<List<StoreApprovalPolicy>>() is { } failure)
            return failure;
        await transaction!.CommitAsync();
        return ServiceResult<List<StoreApprovalPolicy>>.Ok(policies);
    }

    /// <summary>修改規則（整份取代內容，門市不變）；已經建立的叫貨單不受影響（判斷結果已固定在單據上）</summary>
    public async Task<ServiceResult<StoreApprovalPolicy>> UpdateAsync(int id, ApprovalPolicyUpdateRequest req, int userId)
    {
        var policy = await db.ApprovalPolicies.FirstOrDefaultAsync(p => p.Id == id);
        if (policy is null)
            return ServiceResult<StoreApprovalPolicy>.Fail(ResultStatus.NotFound);
        if (!policy.RowVersion.SequenceEqual(req.RowVersion!))
            return ServiceResult<StoreApprovalPolicy>.Fail(ResultStatus.Conflict, "規則剛被其他人修改，請重新整理後再試");

        db.Entry(policy).Property(p => p.RowVersion).OriginalValue = req.RowVersion!;
        req.ApplyTo(policy);
        policy.UpdatedByUserId = userId;
        policy.UpdatedAt = Now;

        var (transaction, busy) = await LockStoresAsync<StoreApprovalPolicy>([policy.StoreId]);
        if (busy is not null)
            return busy;
        await using var _ = transaction;

        if (await FindConflictAsync(policy) is { } conflict)
            return ServiceResult<StoreApprovalPolicy>.Fail(ResultStatus.Conflict, conflict);
        if (await TrySaveAsync<StoreApprovalPolicy>() is { } failure)
            return failure;
        await transaction!.CommitAsync();
        return ServiceResult<StoreApprovalPolicy>.Ok(policy);
    }

    /// <summary>
    /// 刪除規則（軟刪除）：只記錄刪除時間與操作者，資料保留。
    /// 套用過這條規則的叫貨單完全不受影響（不會改變它們的版本號），稽核時也查得到當時的規則內容。
    /// 與修改相同，必須帶上檢視時的版本號：不能刪掉一條剛被別人改過、自己沒看過的規則
    /// </summary>
    public async Task<ServiceResult<StoreApprovalPolicy>> DeleteAsync(int id, byte[] rowVersion, int userId)
    {
        var policy = await db.ApprovalPolicies.FirstOrDefaultAsync(p => p.Id == id);
        if (policy is null)
            return ServiceResult<StoreApprovalPolicy>.Fail(ResultStatus.NotFound);
        if (!policy.RowVersion.SequenceEqual(rowVersion))
            return ServiceResult<StoreApprovalPolicy>.Fail(ResultStatus.Conflict, "規則剛被其他人修改，請重新整理後再試");

        db.Entry(policy).Property(p => p.RowVersion).OriginalValue = rowVersion;
        policy.DeletedAt = Now;
        policy.DeletedByUserId = userId;

        // 與店長送單共用門市鎖：送單時讀到的規則，不會是「正在被刪除」的那一條
        var (transaction, busy) = await LockStoresAsync<StoreApprovalPolicy>([policy.StoreId]);
        if (busy is not null)
            return busy;
        await using var _ = transaction;

        if (await TrySaveAsync<StoreApprovalPolicy>() is { } failure)
            return failure;
        await transaction!.CommitAsync();
        return ServiceResult<StoreApprovalPolicy>.Ok(policy);
    }

    // ---------- 內部方法 ----------

    /// <summary>取得門市鎖；等太久時回傳 503 的結果（而不是讓例外變成 500）</summary>
    private async Task<(IDbContextTransaction? Transaction, ServiceResult<T>? Busy)> LockStoresAsync<T>(IEnumerable<int> storeIds)
        where T : class
    {
        try
        {
            return (await StoreLock.BeginAsync(db, StoreLock.ApprovalOperation, storeIds), null);
        }
        catch (StoreBusyException ex)
        {
            return (null, ServiceResult<T>.Fail(ResultStatus.Busy, ex.Message));
        }
    }

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>這條規則和同門市其他規則有沒有衝突；有的話回傳說明</summary>
    private async Task<string?> FindConflictAsync(StoreApprovalPolicy policy)
    {
        var others = db.ApprovalPolicies.Where(p => p.StoreId == policy.StoreId && p.Id != policy.Id);

        if (policy.IsDefault)
        {
            return await others.AnyAsync(p => p.StartDate == null)
                ? $"門市 {policy.StoreId} 已經有平常規則，請修改原本的規則"
                : null;
        }

        // 期間重疊的條件：A 開始 ≤ B 結束，且 B 開始 ≤ A 結束（端點相同也算重疊，因為兩天都包含在內）
        var overlapping = await others
            .Where(p => p.StartDate != null && p.StartDate <= policy.EndDate && policy.StartDate <= p.EndDate)
            .Select(p => new { p.Name, p.StartDate, p.EndDate })
            .FirstOrDefaultAsync();
        return overlapping is null
            ? null
            : $"門市 {policy.StoreId} 的活動期間與既有的活動規則「{overlapping.Name}」" +
              $"（{overlapping.StartDate?.ToString("yyyy'/'M'/'d", CultureInfo.InvariantCulture)}～" +
              $"{overlapping.EndDate?.ToString("yyyy'/'M'/'d", CultureInfo.InvariantCulture)}）重疊";
    }

    /// <summary>寫入；只把預期中的衝突轉成 409，其他錯誤照常往外拋（與其他 Service 相同的做法）</summary>
    private async Task<ServiceResult<T>?> TrySaveAsync<T>() where T : class
    {
        try
        {
            await db.SaveChangesAsync();
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            return ServiceResult<T>.Fail(ResultStatus.Conflict, "規則剛被其他人修改，請重新整理後再試");
        }
        catch (DbUpdateException ex) when (ex.IsViolationOf(AppDbContext.UxDefaultPolicyPerStore))
        {
            // 檢查之後、寫入之前，剛好有人替同一門市建立了平常規則
            return ServiceResult<T>.Fail(ResultStatus.Conflict, "門市已經有平常規則，請修改原本的規則");
        }
    }
}
