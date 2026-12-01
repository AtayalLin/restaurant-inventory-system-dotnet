using InventoryApi.Auth;
using InventoryApi.Data;
using InventoryApi.Dtos;
using InventoryApi.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Controllers;

/// <summary>
/// 系統設定 API：/api/settings（PR 2-3，設計文件 3.7）。
/// 所有登入者都能查看（前端依設定決定要不要顯示按鈕），只有老闆能修改。
/// </summary>
[ApiController]
[Route("api/settings")]
[Authorize]
public class SettingsController(AppDbContext db, TimeProvider clock) : ControllerBase
{
    [HttpGet]
    public async Task<SettingsResponse> Get()
    {
        // 設定那一筆萬一不存在（例如被誤刪），回傳預設值，而不是 500
        var settings = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Id == SystemSetting.SingletonId)
                       ?? new SystemSetting();
        return new SettingsResponse(settings.OwnerCanCreatePurchaseOrders);
    }

    [HttpPut]
    [Authorize(Roles = Roles.Owner)]
    public async Task<SettingsResponse> Update(SettingsRequest req)
    {
        var settings = await db.SystemSettings.SingleOrDefaultAsync(s => s.Id == SystemSetting.SingletonId);
        if (settings is null)
        {
            // 不存在時補建；Id 是識別欄位，必須明確開啟 IDENTITY_INSERT 才能寫入固定的 Id = 1
            settings = new SystemSetting { Id = SystemSetting.SingletonId };
            db.SystemSettings.Add(settings);
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("SET IDENTITY_INSERT SystemSettings ON");
        }
        settings.OwnerCanCreatePurchaseOrders = req.OwnerCanCreatePurchaseOrders!.Value;
        settings.UpdatedByUserId = User.GetUserId();   // 記錄誰改了設定
        settings.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        try
        {
            await db.SaveChangesAsync();
        }
        finally
        {
            // IDENTITY_INSERT 是連線層級的設定：補建後一定要關閉，不能依賴連線歸還連線池時被重設
            if (db.Database.GetDbConnection().State == System.Data.ConnectionState.Open)
                await db.Database.ExecuteSqlRawAsync("SET IDENTITY_INSERT SystemSettings OFF");
        }
        return new SettingsResponse(settings.OwnerCanCreatePurchaseOrders);
    }
}
