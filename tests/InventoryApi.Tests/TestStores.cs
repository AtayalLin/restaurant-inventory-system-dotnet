using InventoryApi.Auth;
using InventoryApi.Models;
using Microsoft.AspNetCore.Identity;

namespace InventoryApi.Tests;

/// <summary>
/// 建立測試專用的門市與店長帳號。
/// </summary>
/// <remarks>
/// 核准規則屬於「門市層級」的設定：若直接在種子門市（總店）設規則，會改變其他測試的前提
/// （例如「沒有規則時店長不能核准」）。會設定規則的測試，都在自己專用的門市進行，彼此互不影響。
/// </remarks>
public static class TestStores
{
    /// <summary>建立一家新門市與該門市的店長（密碼同示範帳號，可用 ApiFactory.CreateClientAsAsync 登入）</summary>
    public static async Task<(int StoreId, string ManagerUsername)> CreateStoreWithManagerAsync(DatabaseFixture fx)
    {
        await using var db = fx.CreateContext();
        var store = new Store { Name = $"測試門市-{Guid.NewGuid():N}"[..20] };
        db.Stores.Add(store);
        await db.SaveChangesAsync();

        var manager = new AppUser
        {
            Username = $"mgr-{Guid.NewGuid():N}"[..20],
            Role = Roles.Manager,
            StoreId = store.Id,
        };
        manager.PasswordHash = new PasswordHasher<AppUser>().HashPassword(manager, ApiFactory.DemoPassword);
        db.Users.Add(manager);
        await db.SaveChangesAsync();

        return (store.Id, manager.Username);
    }

    /// <summary>在指定門市建立一個員工帳號，回傳帳號名稱（密碼同示範帳號）</summary>
    public static async Task<string> CreateStaffAsync(DatabaseFixture fx, int storeId)
    {
        await using var db = fx.CreateContext();
        var staff = new AppUser { Username = $"staff-{Guid.NewGuid():N}"[..20], Role = Roles.Staff, StoreId = storeId };
        staff.PasswordHash = new PasswordHasher<AppUser>().HashPassword(staff, ApiFactory.DemoPassword);
        db.Users.Add(staff);
        await db.SaveChangesAsync();
        return staff.Username;
    }
}
