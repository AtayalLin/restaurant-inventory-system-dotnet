using System.Globalization;
using InventoryApi.Data;
using InventoryApi.Dtos;
using InventoryApi.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace InventoryApi.Services;

/// <summary>
/// 盤點（PR 2-11，設計文件 3.9 節）：開始、輸入數量（盲盤）、送出、退回重盤、取消、確認並依差異調整庫存。
/// </summary>
/// <remarks>
/// <para>
/// 為什麼要盤點：系統庫存是「理論值」（進貨 − 出餐 − 損耗），實際數量會因為份量不準、遺失、收貨錯誤而不同。
/// 盤點把系統庫存校正成實際數量，差異寫成「盤點」類型的異動紀錄，是差異報表（PR 2-12）裡「無法解釋的差異」的來源。
/// </para>
/// <para>
/// 併發：會改變盤點單的操作（輸入數量、送出、退回、取消、確認）都先鎖住盤點單那一列（UPDLOCK）直到交易結束，
/// 同一張單的操作依序執行：送出之後才到的輸入一定看得到「已送出」，兩次確認只有一次會調整庫存（與 PR 2-9 系統設定相同的做法）。
/// </para>
/// </remarks>
public class InventoryCountService(AppDbContext db, TimeProvider clock)
{
    private const int MaxListRows = 200;
    private const decimal MaxQuantity = 99_999_999.99m;   // 庫存欄位 decimal(10,2) 的上限

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    // ==================== 開始 ====================

    /// <summary>開始盤點：全盤（門市所有食材）或只盤指定的食材。同一家門市同時只能有一張進行中的盤點</summary>
    public async Task<ServiceResult<InventoryCountResponse>> StartAsync(StartInventoryCountRequest req, int? storeScope, int userId, bool byOwner,
        bool canReview)
    {
        if (byOwner && await OwnerBlockedAsync() is { } blocked)
            return blocked;
        var storeId = storeScope ?? req.StoreId;
        if (storeId is null)
            return Fail(ResultStatus.Invalid, "老闆開始盤點時必須指定 storeId");
        if (!await db.Stores.AnyAsync(s => s.Id == storeId))
            return Fail(ResultStatus.Invalid, "指定的門市不存在");

        var partial = req.IngredientIds is not null;   // 空的清單已在 DTO 驗證擋下（不會變成全盤）
        var ingredientIds = partial
            ? await db.Ingredients.Where(i => i.StoreId == storeId && req.IngredientIds!.Contains(i.Id)).Select(i => i.Id).ToListAsync()
            : await db.Ingredients.Where(i => i.StoreId == storeId).Select(i => i.Id).ToListAsync();
        if (partial && ingredientIds.Count != req.IngredientIds!.Distinct().Count())
            return Fail(ResultStatus.Invalid, "有食材不存在或不屬於這家門市");
        if (ingredientIds.Count == 0)
            return Fail(ResultStatus.Invalid, "這家門市還沒有食材，不需要盤點");

        // 先檢查一次，回傳清楚的 409；同時開始的兩張由篩選唯一索引擋下（第二道防線）
        if (await db.InventoryCounts.AnyAsync(c => c.StoreId == storeId
                && (c.Status == InventoryCountStatus.InProgress || c.Status == InventoryCountStatus.Submitted)))
            return Fail(ResultStatus.Conflict, OpenCountExists);

        var now = Now;
        var count = new InventoryCount
        {
            StoreId = storeId.Value,
            Scope = partial ? InventoryCountScope.Partial : InventoryCountScope.Full,
            Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim(),
            StartedByUserId = userId,
            StartedAt = now,
            UpdatedAt = now,
            Lines = ingredientIds.Order().Select(id => new InventoryCountLine { IngredientId = id }).ToList(),
        };
        db.InventoryCounts.Add(count);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex.IsViolationOf(AppDbContext.UxOpenInventoryCountPerStore))
        {
            return Fail(ResultStatus.Conflict, OpenCountExists);
        }
        catch (DbUpdateException ex) when (ex.IsViolationOf(AppDbContext.FkInventoryCountLineIngredient))
        {
            return Fail(ResultStatus.Invalid, "有食材剛被刪除，請重新開始盤點");   // 檢查之後、寫入之前，食材剛好被刪除
        }
        return Ok(await LoadResponseAsync(count.Id, canReview));
    }

    // ==================== 輸入數量 ====================

    /// <summary>
    /// 輸入盤點數量：只能在盤點中；同一項輸入不同的數量會覆蓋。每一項記下「實際數到那一刻」的系統庫存（快照）與單價
    /// </summary>
    /// <remarks>
    /// 數量和原本一樣、也沒有指定時間的項目不更新：前端常把整張表一起送出，
    /// 不能因此把別人早先輸入的快照與輸入者換掉（快照換成較晚的庫存，差異就算錯；輸入者換掉，分工檢查就失準）
    /// </remarks>
    public async Task<ServiceResult<InventoryCountResponse>> CountAsync(int id, CountLinesRequest req, int? storeScope, int userId, bool byOwner,
        bool canReview)
    {
        if (byOwner && await OwnerBlockedAsync() is { } blocked)
            return blocked;

        await using var transaction = await db.Database.BeginTransactionAsync();
        var count = await LockAsync(id, storeScope);
        if (count is null)
            return Fail(ResultStatus.NotFound);
        if (count.Status != InventoryCountStatus.InProgress)
            return Fail(ResultStatus.Conflict, $"盤點單{StatusText(count.Status)}，不能再修改數量");

        var lines = count.Lines.ToDictionary(l => l.IngredientId);
        if (req.Lines!.Any(l => !lines.ContainsKey(l.IngredientId!.Value)))
            return Fail(ResultStatus.Invalid, "有食材不在這張盤點單上");

        var now = Now;
        var changed = new List<(InventoryCountLine Line, decimal Qty, DateTime At)>();
        var overwritesOthers = false;
        foreach (var entry in req.Lines!)
        {
            var line = lines[entry.IngredientId!.Value];
            // 數量沒變、時間沒指定或和原本一樣：不更新（前端把整張表連同原本的時間一起重送時，不會換掉快照與輸入者；
            // 退回重盤時，要重盤的品項已經清空，重新輸入一樣的數量也會更新）
            // 時間比到毫秒：資料庫存到 100 奈秒，一般前端（JavaScript 的 Date）送回來只剩毫秒。
            // 數量沒變時，只有原本輸入的人能改時間；別人整張重送、帶了自己的時間，也不會換掉別人的快照與輸入者
            if (line.CountedQty == entry.CountedQty
                && (entry.CountedAt is null || SameMillisecond(entry.CountedAt.Value.UtcDateTime, line.CountedAt) || line.CountedByUserId != userId))
                continue;
            var at = entry.CountedAt?.UtcDateTime ?? now;
            // 實際盤點時間：不能早於這一項的下限（見 EarliestCountedAt），也不能在未來（不容許誤差：
            // 未來的時間會讓送出時把「數完之後才發生」的出餐補進快照，差異虛增成盤盈）。照送來的時間存、不偷偷改。
            // countedAt 只用在事後補登紙本；即時輸入請不要帶時間，用伺服器的時間
            if (at < EarliestCountedAt(count, line))
                return Fail(ResultStatus.Invalid, "實際盤點時間不能早於開始盤點（或最後一次退回重盤）的時間，請確認裝置的時間是否正確");
            if (at > now)
                return Fail(ResultStatus.Invalid, "實際盤點時間不能晚於現在，請確認裝置的時間是否正確");
            overwritesOthers |= line.CountedQty is not null && line.CountedByUserId != userId;
            changed.Add((line, entry.CountedQty!.Value, at));
        }
        if (changed.Count == 0)
            return Ok(await LoadResponseAsync(id, canReview));

        // 快照＝目前庫存 − 實際盤點時間之後的異動。兩個值必須是同一個時間點的：
        // 1. 先鎖住這些食材（UPDLOCK 到交易結束；指定主鍵索引，鎖才會落在資料列本身。只查 Id 時，查詢可能改走
        //    也含 Id 的非叢集索引，鎖落在那個索引上，和改庫存的 UPDATE（鎖資料列）不衝突，等於沒鎖——完整測試時重現過）。所有改庫存的操作（出餐、收貨、損耗、確認盤點、手動調整）
        //    都是「先改食材、再寫異動紀錄」（InventoryCountTests 驗證順序）：已經改了食材的交易要先提交，這裡才拿得到鎖；
        //    還沒改的被這個鎖擋住，一定還沒寫紀錄。所以拿到鎖之後，這些食材不會有「紀錄寫了、還沒提交」的異動
        // 2. 讀之後的異動紀錄（一般讀取：開啟 READ_COMMITTED_SNAPSHOT 時讀已提交的版本；沒開時遇到別人鎖住的列會等待，
        //    因為所有寫入都先鎖食材，不會互相等待而死結。不用 READPAST：它會跳過「刪除中、之後回滾」的紀錄，快照就少算）
        // 3. 記下每項食材目前最後一筆異動 Id：被第 1 步擋住的操作，之後寫的紀錄 Id 一定比它大，
        //    送出與確認時把「Id 比它大、時間不晚於實際盤點時間」的異動補進快照
        var ids = changed.Select(c => c.Line.IngredientId).Order().ToList();
        var idsJson = System.Text.Json.JsonSerializer.Serialize(ids);
        var current = (await db.Database.SqlQuery<StockSnapshot>(
                $"SELECT Id, Stock, UnitCost FROM Ingredients WITH (UPDLOCK, ROWLOCK, INDEX(PK_Ingredients)) WHERE Id IN (SELECT CAST([value] AS int) FROM OPENJSON({idsJson}))")
            .ToListAsync()).ToDictionary(s => s.Id);
        var earliest = changed.Min(c => c.At);
        var later = await db.Database.SqlQuery<LaterChange>(
                $"SELECT IngredientId, CreatedAt, Change FROM StockLogs WHERE CreatedAt > {earliest} AND IngredientId IN (SELECT CAST([value] AS int) FROM OPENJSON({idsJson}))")
            .ToListAsync();
        var lastLogIds = (await db.Database.SqlQuery<LastLogId>(
                $"SELECT IngredientId, MAX(Id) AS Id FROM StockLogs WHERE IngredientId IN (SELECT CAST([value] AS int) FROM OPENJSON({idsJson})) GROUP BY IngredientId")
            .ToListAsync()).ToDictionary(l => l.IngredientId, l => l.Id);
        foreach (var (line, qty, at) in changed)
        {
            line.CountedQty = qty;
            line.SystemQty = current[line.IngredientId].Stock
                             - later.Where(l => l.IngredientId == line.IngredientId && l.CreatedAt > at).Sum(l => l.Change);
            line.UnitCost = current[line.IngredientId].UnitCost;
            line.CountedByUserId = userId;
            line.CountedAt = at;
            line.SnapshotLogId = lastLogIds.GetValueOrDefault(line.IngredientId);
        }
        AddParticipant(count, userId);
        // 有設差異門檻時，改了別人輸入的數量就記下「要老闆」：否則看得到庫存的店長可以把員工數到的短少改成系統數量，
        // 差異歸零後自己送出、取消或交給別的店長確認，老闆不會知道（只看已數品項算 % 會誤判，所以不用 % 判斷）
        if (overwritesOthers && (await db.GetSystemSettingAsync()).CountVarianceApprovalPercent > 0)
            count.OwnerApprovalRequired = true;
        // 讓盤點單的版本號前進：退回、取消可以帶「檢視時的版本號」，盤點中的舊畫面取消時要回 409，不能丟掉剛輸入的數量
        db.Entry(count).Property(c => c.Status).IsModified = true;
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Ok(await LoadResponseAsync(id, canReview));
    }

    /// <summary>
    /// 一項的實際盤點時間下限：退回時要重盤（被清空、或清空後重新輸入）的品項，不能早於最後一次退回（退回之前數的不算重盤）；
    /// 退回時保留的品項（數量是退回之前輸入的）沿用開始盤點的時間，修正數量時可以帶回原本的時間
    /// </summary>
    private static DateTime EarliestCountedAt(InventoryCount count, InventoryCountLine line) =>
        count.ReturnedAt is { } returnedAt && !(line.CountedAt < returnedAt) ? returnedAt : count.StartedAt;

    private static bool SameMillisecond(DateTime a, DateTime? b) =>
        b is { } other && a.Ticks / TimeSpan.TicksPerMillisecond == other.Ticks / TimeSpan.TicksPerMillisecond;

    private record StockSnapshot(int Id, decimal Stock, decimal UnitCost);
    private record LastLogId(int IngredientId, int Id);

    private static void AddParticipant(InventoryCount count, int userId)
    {
        if (count.Participants.All(p => p.UserId != userId))
            count.Participants.Add(new InventoryCountParticipant { UserId = userId });
    }
    private record SnapshotCatchUp(int IngredientId, decimal Change, int LastId);

    /// <summary>
    /// 把「取快照之後才寫入、但時間不晚於實際盤點時間」的異動補進系統數量（見 CountAsync 第 3 步）。
    /// 補完把 SnapshotLogId 推到補過的最後一筆，重複執行不會重複補。
    /// </summary>
    /// <returns>是否有補</returns>
    private async Task<bool> CatchUpSnapshotsAsync(InventoryCount count)
    {
        var lines = count.Lines.Where(l => l.CountedQty is not null && l.SnapshotLogId is not null).ToList();
        if (lines.Count == 0) return false;
        // 和 CountAsync 第 1 步相同，先鎖住這些食材（依 Id 排序、指定主鍵索引）：已經改了庫存、正在寫紀錄的交易要先提交，才讀得到它的紀錄
        var lockIdsJson = System.Text.Json.JsonSerializer.Serialize(lines.Select(l => l.IngredientId).Order());
        await db.Database.ExecuteSqlAsync(
            $"SELECT Id FROM Ingredients WITH (UPDLOCK, ROWLOCK, INDEX(PK_Ingredients)) WHERE Id IN (SELECT CAST([value] AS int) FROM OPENJSON({lockIdsJson}))");
        var json = System.Text.Json.JsonSerializer.Serialize(lines.Select(l => new
        {
            i = l.IngredientId, s = l.SnapshotLogId, t = l.CountedAt!.Value.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture),
        }));
        // 同一項食材的異動依「先鎖食材、再寫紀錄」的順序，寫入的 Id 順序就是提交的順序：
        // 讀到的最大 Id 之前不會有還沒提交的紀錄，把 SnapshotLogId 推過去不會漏補
        var rows = await db.Database.SqlQuery<SnapshotCatchUp>(
                $"SELECT j.i AS IngredientId, SUM(l.Change) AS Change, MAX(l.Id) AS LastId FROM OPENJSON({json}) WITH (i int, s int, t datetime2) j JOIN StockLogs l ON l.IngredientId = j.i AND l.Id > j.s AND l.CreatedAt <= j.t GROUP BY j.i")
            .ToListAsync();
        foreach (var row in rows)
        {
            var line = lines.Single(l => l.IngredientId == row.IngredientId);
            line.SystemQty += row.Change;
            line.SnapshotLogId = row.LastId;
        }
        return rows.Count > 0;
    }
    private record LaterChange(int IngredientId, DateTime CreatedAt, decimal Change);

    // ==================== 送出、退回、取消 ====================

    /// <summary>送出：所有品項都盤完才能送出；送出後數量不能再改，等店長確認</summary>
    public async Task<ServiceResult<InventoryCountResponse>> SubmitAsync(int id, int? storeScope, int userId, bool byOwner, bool canReview)
    {
        if (byOwner && await OwnerBlockedAsync() is { } blocked)
            return blocked;

        await using var transaction = await db.Database.BeginTransactionAsync();
        var count = await LockAsync(id, storeScope);
        if (count is null)
            return Fail(ResultStatus.NotFound);
        if (count.Status != InventoryCountStatus.InProgress)
            return Fail(ResultStatus.Conflict, $"盤點單{StatusText(count.Status)}，不能送出");

        var missing = count.Lines.Where(l => l.CountedQty is null).Select(l => l.Ingredient!.Name).ToList();
        if (missing.Count > 0)
            return Fail(ResultStatus.Unprocessable, $"還有 {missing.Count} 項沒有盤：{string.Join("、", missing.Take(20))}" +
                                                    (missing.Count > 20 ? "⋯" : ""));

        // 送出前把快照之後才寫入、但時間早於盤點的異動補進系統數量
        await CatchUpSnapshotsAsync(count);
        count.OwnerApprovalRequired |= RequiresOwnerApproval(Summarize(count), await db.GetSystemSettingAsync());
        AddParticipant(count, userId);

        count.Status = InventoryCountStatus.Submitted;
        count.SubmittedByUserId = userId;
        count.SubmittedAt = count.UpdatedAt = Now;
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Ok(await LoadResponseAsync(id, canReview));
    }

    /// <summary>退回重盤：待確認 → 盤點中（確認的人覺得差異不合理時，請盤點的人再數一次）</summary>
    /// <remarks>
    /// 退回屬於檢視（與確認同一項權限），老闆不受「老闆參與日常作業」的設定限制：
    /// 差異超過門檻的單只有老闆能確認，老闆也必須能退回
    /// </remarks>
    /// <param name="recountIngredientIds">要重盤的食材；null＝全部。這些品項的數量與快照會清空，必須重新輸入才能再送出
    /// （其他品項保留原本的數量與快照：前端整張重送時，數量沒變的品項不會被當成重盤）</param>
    public Task<ServiceResult<InventoryCountResponse>> ReturnAsync(int id, string reason, IReadOnlyCollection<int>? recountIngredientIds,
        byte[]? rowVersion, int? storeScope, int userId) =>
        ChangeStatusAsync(id, storeScope, rowVersion, [InventoryCountStatus.Submitted], count =>
        {
            if (recountIngredientIds is not null && recountIngredientIds.Any(i => count.Lines.All(l => l.IngredientId != i)))
                return Task.FromResult<ServiceResult<InventoryCountResponse>?>(Fail(ResultStatus.Invalid, "要重盤的食材不在這張盤點單上"));
            foreach (var line in count.Lines.Where(l => recountIngredientIds is null || recountIngredientIds.Contains(l.IngredientId)))
            {
                line.CountedQty = line.SystemQty = line.UnitCost = null;
                line.CountedByUserId = line.SnapshotLogId = null;
                line.CountedAt = null;
            }
            count.Status = InventoryCountStatus.InProgress;
            count.SubmittedByUserId = null;
            count.SubmittedAt = null;
            count.ReturnedByUserId = userId;
            count.ReturnedAt = Now;
            count.ReturnReason = reason.Trim();   // 另外保存：之後取消會蓋掉 ReturnOrCancelReason
            count.ReturnOrCancelReason = reason.Trim();
            return Task.FromResult<ServiceResult<InventoryCountResponse>?>(null);
        }, "退回重盤");

    /// <summary>取消：完成以前都可以取消，不調整庫存</summary>
    /// <remarks>
    /// <para>
    /// 已經數到的品項差異超過門檻（需要老闆確認）時，只有老闆能取消：否則店長取消之後重開一張，就能避開老闆確認。
    /// 不分盤點中或待確認（店長可以先退回、再取消）
    /// </para>
    /// <para>取消屬於檢視（與確認、退回同一項權限），老闆不受「老闆參與日常作業」的設定限制：超過門檻的單只有老闆能處理</para>
    /// </remarks>
    public Task<ServiceResult<InventoryCountResponse>> CancelAsync(int id, string reason, byte[]? rowVersion, int? storeScope, int userId, bool byOwner) =>
        ChangeStatusAsync(id, storeScope, rowVersion, [InventoryCountStatus.InProgress, InventoryCountStatus.Submitted], async count =>
        {
            // 先補上較晚寫入的異動，和確認時用同樣的數字判斷門檻
            await CatchUpSnapshotsAsync(count);
            // 有設差異門檻（盤點管控）時，已經有輸入數量的單，取消（丟掉盤點資料）要老闆：盤點中只數了部分品項，
            // 用已數品項算差異 % 不準，所以不用 % 判斷。沒有門檻的小店照常可以取消
            var settings = await db.GetSystemSettingAsync();
            // 退回過也算（退回時要重盤的品項被清空，看不出曾經數過）：否則店長可以先退回全部、再取消
            var hasCounts = count.ReturnedAt is not null || count.Lines.Any(l => l.CountedQty is not null);
            if (!byOwner && StickyOwnerApproval(count, settings))
                return Fail(ResultStatus.Forbidden, "這張盤點單需要老闆確認（送出時差異曾超過門檻，或盤點中有人改過別人輸入的數量），只有老闆能取消；數字有疑問請退回重盤");
            if (!byOwner && settings.CountVarianceApprovalPercent > 0 && hasCounts)
                return Fail(ResultStatus.Forbidden, "已開啟盤點管控：已經輸入數量的盤點單只有老闆能取消；數字有疑問請退回重盤");
            count.Status = InventoryCountStatus.Cancelled;
            count.CancelledByUserId = userId;
            count.CancelledAt = Now;
            count.ReturnOrCancelReason = reason.Trim();
            return null;
        }, "取消");

    /// <param name="rowVersion">檢視時的版本號（選填）：有帶就比對，舊畫面做的退回、取消回 409（例如別的店長剛退回、員工已重盤再送出）</param>
    private async Task<ServiceResult<InventoryCountResponse>> ChangeStatusAsync(int id, int? storeScope, byte[]? rowVersion,
        InventoryCountStatus[] allowed, Func<InventoryCount, Task<ServiceResult<InventoryCountResponse>?>> change, string action)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var count = await LockAsync(id, storeScope);
        if (count is null)
            return Fail(ResultStatus.NotFound);
        if (!allowed.Contains(count.Status))
            return Fail(ResultStatus.Conflict, $"盤點單{StatusText(count.Status)}，不能{action}");
        if (rowVersion is not null && !count.RowVersion.SequenceEqual(rowVersion))
            return Fail(ResultStatus.Conflict, "盤點單剛被修改，請重新整理，確認看到的是最新的內容");
        if (await change(count) is { } refused)
            return refused;
        count.UpdatedAt = Now;
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Ok(await LoadResponseAsync(id, canReview: true));   // 退回、取消只有老闆、店長能做（Controller 的 [Authorize]）
    }

    // ==================== 確認 ====================

    /// <summary>
    /// 確認：依差異調整庫存（庫存 ＋＝ 盤點數量 − 快照），差異寫成「盤點」類型的異動紀錄。
    /// 檢查順序：狀態 → 版本號 → 分工 → 差異門檻 → 調整後不能是負數
    /// </summary>
    /// <param name="byOwner">老闆確認不受「老闆參與日常作業」的設定限制（確認屬於核准，與核准叫貨單相同）</param>
    public async Task<ServiceResult<InventoryCountResponse>> ConfirmAsync(int id, byte[] rowVersion, int? storeScope, int userId, bool byOwner)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var count = await LockAsync(id, storeScope);
        if (count is null)
            return Fail(ResultStatus.NotFound);
        // 先檢查狀態再比對版本：拿舊畫面確認一張已完成的單，「已完成」比「請重新整理」更有幫助
        if (count.Status != InventoryCountStatus.Submitted)
            return Fail(ResultStatus.Conflict, $"盤點單{StatusText(count.Status)}，不能確認");
        if (!count.RowVersion.SequenceEqual(rowVersion))
            return Fail(ResultStatus.Conflict, "盤點單剛被修改（例如退回重盤後又送出），請重新整理，確認看到的是最新的數字");
        // 送出之後才提交、但時間早於盤點的異動（很少見）：補進系統數量並保存，請確認的人重新看過數字（確認的必須是看到的數字）
        if (await CatchUpSnapshotsAsync(count))
        {
            db.Entry(count).Property(c => c.Status).IsModified = true;   // 讓版本號前進：拿舊版本號重送也會被擋下，一定要重新看過
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return Fail(ResultStatus.Conflict, "系統數量剛補上一筆較早的庫存異動，差異已更新，請重新整理後再確認");
        }

        var settings = await db.GetSystemSettingAsync();
        // 參與名單包含曾經輸入或送出的所有人（別人重新輸入、退回都不會把人移出名單）
        var isCounter = count.Participants.Any(p => p.UserId == userId);
        var summary = Summarize(count);
        var needsOwner = StickyOwnerApproval(count, settings) || RequiresOwnerApproval(summary, settings);
        if (isCounter && settings.RequireSeparateCountConfirmer)
            return Fail(ResultStatus.Forbidden, "系統設定要求盤點的人和確認的人分開：你有輸入數量或送出這張盤點單，請由沒有參與盤點的店長或老闆確認" +
                (byOwner && needsOwner ? "；這張差異超過門檻，必須由老闆確認，請由其他老闆帳號確認，或退回由其他人重盤" : ""));

        if (needsOwner && !byOwner && !RequiresOwnerApproval(summary, settings))
            return Fail(ResultStatus.Forbidden, "這張盤點單在送出時差異曾超過門檻，或盤點中有人改過別人輸入的數量，需要老闆確認");
        if (needsOwner && !byOwner)
            return Fail(ResultStatus.Forbidden, summary.UnpricedVarianceLines > 0
                ? $"有 {summary.UnpricedVarianceLines} 項沒有設定單價的食材有差異（算不出金額，無法和門檻比較），需要老闆確認"
                : summary.SystemValue > 0
                    ? string.Create(CultureInfo.InvariantCulture,
                        $"差異 {summary.AbsVarianceValue / summary.SystemValue * 100:0.0#}% 超過門檻 {settings.CountVarianceApprovalPercent:0.0}%，需要老闆確認")
                    : "系統庫存價值為 0，無法算出差異 %；有差異就需要老闆確認");

        // 調整後不能是負數：數完之後出餐用掉的量超過實際數量（系統庫存原本就高估）。先列出所有會變成負數的品項
        var variances = count.Lines.Where(l => l.CountedQty != l.SystemQty)
            .Select(l => (Line: l, Variance: l.CountedQty!.Value - l.SystemQty!.Value)).OrderBy(x => x.Line.IngredientId).ToList();
        var ids = variances.Select(v => v.Line.IngredientId).ToList();
        var stocks = await db.Ingredients.AsNoTracking().Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.Stock);
        var negative = variances.Where(v => stocks[v.Line.IngredientId] + v.Variance < 0).ToList();
        if (negative.Count > 0)
            return Fail(ResultStatus.Unprocessable, "以下食材調整後的庫存會小於 0（數完之後出餐用掉的量超過實際數量），請退回重盤這些食材：" +
                string.Join("、", negative.Select(v => v.Line.Ingredient!.Name)));
        var overflow = variances.Where(v => stocks[v.Line.IngredientId] + v.Variance > MaxQuantity).ToList();
        if (overflow.Count > 0)
            return Fail(ResultStatus.Unprocessable, string.Create(CultureInfo.InvariantCulture,
                $"以下食材調整後的庫存會超過上限 {MaxQuantity:N2}（盤點數量可能輸入錯誤），請退回重盤這些食材：") +
                string.Join("、", overflow.Select(v => v.Line.Ingredient!.Name)));

        // 庫存以單一 UPDATE 加上差異（不是設成盤點數量）：數完之後的出餐與收貨照樣算進去。
        // 依食材 Id 由小到大更新（避免死結）；上限條件寫在 UPDATE 裡，影響 0 筆就整筆回滾（交易在離開時自動回滾）。
        // 先改庫存、再寫異動紀錄與狀態（所有改庫存的操作都一樣，見 CountAsync 的說明）
        foreach (var (line, variance) in variances)
        {
            var updated = await db.Ingredients
                .Where(i => i.Id == line.IngredientId && i.Stock + variance >= 0 && i.Stock + variance <= MaxQuantity)
                .ExecuteUpdateAsync(x => x.SetProperty(i => i.Stock, i => i.Stock + variance));
            if (updated == 0)
                return Fail(ResultStatus.Unprocessable,
                    $"{line.Ingredient!.Name} 的庫存剛被其他人改變，調整後會小於 0 或超過上限，整張沒有確認，請重新整理後再試");
        }
        var now = Now;
        foreach (var (line, variance) in variances)
        {
            db.StockLogs.Add(new StockLog
            {
                IngredientId = line.IngredientId,
                Change = variance,
                Type = StockLogType.Count,
                Reason = $"盤點差異（盤點單 #{count.Id}）",
                UnitCost = line.UnitCost!.Value,
                InventoryCountId = count.Id,
                CreatedByUserId = userId,
                // 記在實際盤點的時間，不是確認的時間：月底盤點、隔天才確認，差異仍屬於盤點的那個月（業界依盤點日入帳）
                CreatedAt = line.CountedAt!.Value,
            });
        }
        count.Status = InventoryCountStatus.Completed;
        count.ConfirmedByUserId = userId;
        count.ConfirmedAt = count.UpdatedAt = now;
        count.ConfirmedByCounter = isCounter;
        await db.SaveChangesAsync();

        await transaction.CommitAsync();
        return Ok(await LoadResponseAsync(id, canReview: true));   // 確認只有老闆、店長能做（Controller 的 [Authorize]）
    }

    // ==================== 查詢 ====================

    /// <summary>一張盤點單；canReview＝老闆、店長（確認的人）：送出之後才看得到系統數量與差異（盲盤）</summary>
    public async Task<InventoryCountResponse?> GetAsync(int id, int? storeScope, bool canReview)
    {
        var exists = await Visible(storeScope).AnyAsync(c => c.Id == id);
        return exists ? await LoadResponseAsync(id, canReview) : null;
    }

    /// <summary>盤點單列表（新的在前，最多 200 筆）</summary>
    public async Task<List<InventoryCountSummary>> ListAsync(int? storeScope, InventoryCountStatus? status, int take)
    {
        var counts = await Visible(storeScope).AsNoTracking()
            .Where(c => status == null || c.Status == status)
            .OrderByDescending(c => c.StartedAt).ThenByDescending(c => c.Id)
            .Take(Math.Clamp(take, 1, MaxListRows))
            .Select(c => new
            {
                c.Id, c.StoreId, c.Scope, c.Status, c.StartedByUserId, StartedBy = c.StartedBy!.Username, c.StartedAt,
                c.SubmittedAt, c.ConfirmedAt, LineCount = c.Lines.Count, Counted = c.Lines.Count(l => l.CountedQty != null),
            })
            .ToListAsync();
        return counts.Select(c => new InventoryCountSummary(c.Id, c.StoreId, c.Scope.ToString(), c.Status.ToString(),
            new UserStamp(c.StartedByUserId, c.StartedBy, c.StartedAt), c.SubmittedAt, c.ConfirmedAt, c.LineCount, c.Counted)).ToList();
    }

    // ==================== 內部方法 ====================

    private const string OpenCountExists = "這家門市已經有一張進行中（盤點中或待確認）的盤點，請先完成或取消";

    /// <summary>在目前的交易中鎖住盤點單那一列（UPDLOCK、HOLDLOCK，直到交易結束），並載入品項與食材</summary>
    private async Task<InventoryCount?> LockAsync(int id, int? storeScope)
    {
        var count = await db.InventoryCounts
            .FromSql($"SELECT * FROM InventoryCounts WITH (UPDLOCK, HOLDLOCK) WHERE Id = {id}")
            .Include(c => c.Lines).ThenInclude(l => l.Ingredient)
            .Include(c => c.Participants)
            .AsSplitQuery()
            .SingleOrDefaultAsync();
        // 他店的盤點單：一樣回「找不到」，不透露其他門市有哪些盤點單
        return count is not null && (storeScope is null || count.StoreId == storeScope) ? count : null;
    }

    private IQueryable<InventoryCount> Visible(int? storeScope) =>
        storeScope is null ? db.InventoryCounts : db.InventoryCounts.Where(c => c.StoreId == storeScope);

    /// <summary>老闆在「老闆不參與日常作業」（大型連鎖）時，不能開始、輸入、送出（確認、退回、取消不受限）</summary>
    private async Task<ServiceResult<InventoryCountResponse>?> OwnerBlockedAsync() =>
        (await db.GetSystemSettingAsync()).OwnerCanCreatePurchaseOrders
            ? null
            : Fail(ResultStatus.Forbidden, "系統設定為「老闆不參與日常作業」，盤點請由門市人員進行（老闆仍可確認）");

    /// <summary>
    /// 在進行中盤點單上的食材，以及那張單的狀態（盤點中或待確認）。用途：
    /// <list type="bullet">
    /// <item>禁止手動調整庫存：兩種狀態都算，否則確認時差異會被算兩次</item>
    /// <item>盲盤：對「盤點的人」隱藏庫存，見 <see cref="StockVisibilityFor"/></item>
    /// </list>
    /// </summary>
    public static async Task<Dictionary<int, InventoryCountStatus>> OpenCountStatusesAsync(AppDbContext db, IReadOnlyCollection<int> ingredientIds)
    {
        if (ingredientIds.Count == 0) return [];
        var rows = await db.InventoryCounts.AsNoTracking()
            .Where(c => c.Status == InventoryCountStatus.InProgress || c.Status == InventoryCountStatus.Submitted)
            .SelectMany(c => c.Lines.Select(l => new { l.IngredientId, c.Status }))
            .Where(x => ingredientIds.Contains(x.IngredientId))
            .ToListAsync();
        return rows.GroupBy(x => x.IngredientId).ToDictionary(g => g.Key, g => g.First().Status);   // 同一家店同時只有一張進行中的盤點
    }

    /// <summary>
    /// 盲盤時，盤點的人（員工）看得到多少（老闆、店長是確認的人，不隱藏）：
    /// <list type="bullet">
    /// <item>盤點中：全部隱藏（庫存、建議叫貨量、是否低於安全庫存，也不列在低庫存清單）</item>
    /// <item>待確認：仍然隱藏數字（退回重盤後又要盤，送出時看到數字就能照抄），
    /// 但保留「低於安全庫存」與低庫存清單（不含數字）：連鎖的大差異要等老闆確認，可能等上好幾天，現場仍要知道該補什麼</item>
    /// </list>
    /// </summary>
    public static StockVisibility StockVisibilityFor(InventoryCountStatus? openStatus) => openStatus switch
    {
        InventoryCountStatus.InProgress => StockVisibility.Hidden,
        InventoryCountStatus.Submitted => StockVisibility.NumbersHidden,
        _ => StockVisibility.Visible,
    };

    /// <param name="UnpricedVarianceLines">沒有設定單價（0）但有數量差異的品項數：差異金額是 0，金額門檻看不到它們</param>
    private record CountSummary(decimal SystemValue, decimal VarianceValue, decimal AbsVarianceValue, decimal? VariancePercent,
        int UnpricedVarianceLines);

    /// <summary>差異的合計：差異金額（淨額）、絕對值合計，以及絕對值占系統庫存價值的 %（正負互相抵銷也看得出差異大）</summary>
    private static CountSummary Summarize(InventoryCount count)
    {
        var counted = count.Lines.Where(l => l.CountedQty is not null).ToList();
        var systemValue = counted.Sum(l => l.SystemQty!.Value * l.UnitCost!.Value);
        var net = counted.Sum(l => (l.CountedQty!.Value - l.SystemQty!.Value) * l.UnitCost!.Value);
        var abs = counted.Sum(l => Math.Abs(l.CountedQty!.Value - l.SystemQty!.Value) * l.UnitCost!.Value);
        decimal? percent = systemValue > 0 ? decimal.Round(abs / systemValue * 100, 1, MidpointRounding.AwayFromZero) : null;
        var unpriced = counted.Count(l => l.UnitCost == 0 && l.CountedQty != l.SystemQty);
        return new CountSummary(systemValue, net, abs, percent, unpriced);
    }

    /// <summary>需要老闆的標記（送出時曾超過門檻，或改過別人輸入的數量）；老闆之後把門檻改成 0（不設），就不再要求</summary>
    private static bool StickyOwnerApproval(InventoryCount count, SystemSetting settings) =>
        count.OwnerApprovalRequired && settings.CountVarianceApprovalPercent > 0;

    /// <summary>
    /// 差異超過門檻要老闆確認（門檻 0＝不設）；系統庫存價值為 0 時，只要有差異就算超過。
    /// 用沒有四捨五入的比例比較（abs × 100 &gt; 門檻 × 系統價值）：先四捨五入成一位小數，2.04% 會變成 2.0%，門檻 2% 就擋不住。
    /// 沒有設定單價的食材有數量差異時也算超過：金額是 0，否則短少再多都不會被擋（店長自己建立的食材單價預設是 0）
    /// </summary>
    private static bool RequiresOwnerApproval(CountSummary summary, SystemSetting settings)
    {
        var threshold = settings.CountVarianceApprovalPercent;
        if (threshold <= 0) return false;
        if (summary.UnpricedVarianceLines > 0) return true;
        return summary.SystemValue > 0
            ? summary.AbsVarianceValue * 100 > threshold * summary.SystemValue
            : summary.AbsVarianceValue > 0;
    }

    private async Task<InventoryCountResponse> LoadResponseAsync(int id, bool canReview)
    {
        db.ChangeTracker.Clear();
        var count = await db.InventoryCounts.AsNoTracking()
            .Include(c => c.Lines).ThenInclude(l => l.Ingredient)
            .Include(c => c.StartedBy).Include(c => c.SubmittedBy).Include(c => c.ConfirmedBy)
            .SingleAsync(c => c.Id == id);
        var userIds = count.Lines.Select(l => l.CountedByUserId).Where(u => u is not null).Distinct().ToList();
        var names = await db.Users.Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Username);

        // 盲盤：盤點中誰都看不到系統數量；送出之後只有確認的人（老闆、店長）看得到。
        // 已取消的單也給確認的人看（稽核：門檻以下被取消的單，事後要查得到當時差多少；沒數過的品項本來就是 null）
        var showSystem = canReview && count.Status is InventoryCountStatus.Submitted or InventoryCountStatus.Completed or InventoryCountStatus.Cancelled;
        var summary = Summarize(count);
        var settings = showSystem ? await db.GetSystemSettingAsync() : null;
        return new InventoryCountResponse(
            count.Id, count.StoreId, count.Scope.ToString(), count.Status.ToString(), count.Note,
            new UserStamp(count.StartedByUserId, count.StartedBy!.Username, count.StartedAt),
            Stamp(count.SubmittedByUserId, count.SubmittedBy, count.SubmittedAt),
            Stamp(count.ConfirmedByUserId, count.ConfirmedBy, count.ConfirmedAt),
            count.ConfirmedByCounter, count.ReturnOrCancelReason, count.ReturnReason,
            count.Lines.Count, count.Lines.Count(l => l.CountedQty is not null),
            count.Lines.OrderBy(l => l.Ingredient!.Name, StringComparer.Ordinal).ThenBy(l => l.IngredientId).Select(l =>
            {
                var variance = l.CountedQty - l.SystemQty;
                return new InventoryCountLineResponse(l.IngredientId, l.Ingredient!.Name, l.Ingredient.Unit, l.CountedQty,
                    l.CountedByUserId is { } u ? names.GetValueOrDefault(u) : null, l.CountedAt,
                    showSystem ? l.SystemQty : null,
                    showSystem ? variance : null,
                    showSystem && variance is not null ? PurchaseOrderResponse.RoundMoney(variance.Value * l.UnitCost!.Value) : null);
            }).ToList(),
            showSystem ? PurchaseOrderResponse.RoundMoney(summary.SystemValue) : null,
            showSystem ? PurchaseOrderResponse.RoundMoney(summary.VarianceValue) : null,
            showSystem ? summary.VariancePercent : null,
            showSystem && count.Status == InventoryCountStatus.Submitted ? StickyOwnerApproval(count, settings!) || RequiresOwnerApproval(summary, settings!) : null,
            count.RowVersion);
    }

    private static UserStamp? Stamp(int? userId, AppUser? user, DateTime? at) =>
        userId is int id && at is DateTime time ? new UserStamp(id, user?.Username ?? "", time) : null;

    private static string StatusText(InventoryCountStatus status) => status switch
    {
        InventoryCountStatus.InProgress => "還在盤點中",
        InventoryCountStatus.Submitted => "已送出、等待確認",
        InventoryCountStatus.Completed => "已完成",
        InventoryCountStatus.Cancelled => "已取消",
        _ => status.ToString(),
    };

    private static ServiceResult<InventoryCountResponse> Ok(InventoryCountResponse value) => ServiceResult<InventoryCountResponse>.Ok(value);
    private static ServiceResult<InventoryCountResponse> Fail(ResultStatus status, string? error = null) =>
        ServiceResult<InventoryCountResponse>.Fail(status, error);
}
