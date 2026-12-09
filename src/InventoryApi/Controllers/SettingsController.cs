using InventoryApi.Auth;
using InventoryApi.Data;
using InventoryApi.Dtos;
using InventoryApi.Models;
using InventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Controllers;

/// <summary>
/// 系統設定 API：/api/settings（PR 2-3、2-9，設計文件 3.7、3.9）。
/// 所有登入者都能查看（前端依設定決定要不要顯示按鈕），只有老闆能修改。
/// </summary>
[ApiController]
[Route("api/settings")]
[Authorize]
public class SettingsController(AppDbContext db, TimeProvider clock) : ControllerBase
{
    [HttpGet]
    public async Task<SettingsResponse> Get() =>
        SettingsResponse.From(await db.GetSystemSettingAsync());   // 設定那一筆不存在時回傳預設值，而不是 500

    /// <summary>修改個別設定：只改有送的項目</summary>
    [HttpPut]
    [Authorize(Roles = Roles.Owner)]
    public Task<IActionResult> Update(SettingsRequest req) => SaveAsync(settings =>
    {
        if (req.OwnerCanCreatePurchaseOrders is bool ownerCanCreate)
            settings.OwnerCanCreatePurchaseOrders = ownerCanCreate;
        if (req.ReportingPeriod is string period)
            settings.ReportingPeriod = Enum.Parse<ReportingPeriodType>(period);
        if (req.PeriodAnchorDate is DateOnly anchor)
            settings.PeriodAnchorDate = anchor;
        if (req.TargetFoodCostPercent is decimal food)
            settings.TargetFoodCostPercent = food;
        if (req.TargetLaborCostPercent is decimal labor)
            settings.TargetLaborCostPercent = labor;
        if (req.RequireSeparateCountConfirmer is bool separate)
            settings.RequireSeparateCountConfirmer = separate;
        if (req.CountVarianceApprovalPercent is decimal threshold)
            settings.CountVarianceApprovalPercent = threshold;
        if (req.FoodVarianceAlertPercent is decimal alert)
            settings.FoodVarianceAlertPercent = alert;
        if (req.RequireFullCountToClose is bool requireCount)
            settings.RequireFullCountToClose = requireCount;

        if (req.ReportingPeriod == nameof(ReportingPeriodType.CalendarMonth))
        {
            // 明確改回自然月：起始日用不到，一併清掉（才不會一直被列為「已自訂」）。
            // 同時又送起始日是矛盾的要求，回 400，而不是悄悄丟掉送來的值
            if (req.PeriodAnchorDate is not null)
                return "自然月用不到 periodAnchorDate；要改用 13 期請送 reportingPeriod = FourWeekPeriods";
            settings.PeriodAnchorDate = null;
        }
        // 只送起始日（例如先設好起始日、之後再切換成 13 期）：保留，不清掉

        // 13 期一定要有起始日（不論起始日是這次送的，還是原本就有）；資料庫的 CHECK 約束是第二道防線
        if (settings.ReportingPeriod == ReportingPeriodType.FourWeekPeriods && settings.PeriodAnchorDate is null)
            return "使用 13 期時必須提供 periodAnchorDate（第 1 期的開始日期）";
        // 主要成本＝食材＋人事：用合併後的值檢查（PUT 可能只送其中一項）
        return settings.TargetFoodCostPercent + settings.TargetLaborCostPercent > 100
            ? "食材與人事成本率目標加起來（主要成本）不能超過 100%"
            : null;
    });

    /// <summary>
    /// 套用規模與業態的建議值（PR 2-9）：記下規模與業態，跟規模、業態有關的項目（老闆可不可以建單、成本目標值、
    /// PR 2-11 的盤點管控：盤點與確認分開、差異門檻）回到建議值，自己調過的值會被重設；
    /// 報表期間和規模、業態無關，不會被重設。之後仍可以用 PUT 個別調整，回應的 customizations 會列出和建議值不同的項目
    /// </summary>
    [HttpPost("preset")]
    [Authorize(Roles = Roles.Owner)]
    public Task<IActionResult> ApplyPreset(SettingsPresetRequest req) => SaveAsync(settings =>
    {
        RestaurantPresets.Apply(settings, Enum.Parse<RestaurantScale>(req.Scale!), Enum.Parse<BusinessType>(req.BusinessType!));
        return null;
    });

    /// <summary>載入設定、套用修改、驗證、儲存；<paramref name="change"/> 回傳錯誤訊息時回 400，什麼都不寫入</summary>
    /// <remarks>
    /// 讀取時就鎖住設定那一列（UPDLOCK），直到交易結束：兩個修改同時進來時第二個會等第一個寫完，
    /// 再讀到最新的值、在上面套用自己的修改。否則各自用讀到的舊值寫回，先寫的修改會被後寫的蓋掉（遺失更新），
    /// 或拼出違反約束的組合。HOLDLOCK 讓「那一列不存在」時也會鎖住，兩個請求不會同時補建
    /// </remarks>
    private async Task<IActionResult> SaveAsync(Func<SystemSetting, string?> change)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var settings = await db.SystemSettings
            .FromSql($"SELECT * FROM SystemSettings WITH (UPDLOCK, HOLDLOCK) WHERE Id = {SystemSetting.SingletonId}")
            .SingleOrDefaultAsync();
        var missing = settings is null;
        // 不存在時補建（例如被誤刪）；新物件的初始值就是預設值
        settings ??= new SystemSetting { Id = SystemSetting.SingletonId };

        if (change(settings) is { } error)
            return Problem(statusCode: 400, title: error);

        settings.UpdatedByUserId = User.GetUserId();   // 記錄誰改了設定
        settings.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        if (missing)
        {
            // Id 是識別欄位，必須明確開啟 IDENTITY_INSERT 才能寫入固定的 Id = 1
            db.SystemSettings.Add(settings);
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("SET IDENTITY_INSERT SystemSettings ON");
        }
        try
        {
            await db.SaveChangesAsync();
        }
        finally
        {
            // IDENTITY_INSERT 是連線層級的設定：補建後一定要關閉，不能依賴連線歸還連線池時被重設
            if (missing && db.Database.GetDbConnection().State == System.Data.ConnectionState.Open)
                await db.Database.ExecuteSqlRawAsync("SET IDENTITY_INSERT SystemSettings OFF");
        }
        await transaction.CommitAsync();
        return Ok(SettingsResponse.From(settings));
    }
}
