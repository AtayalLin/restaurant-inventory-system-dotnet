namespace InventoryApi.Auth;

/// <summary>
/// 角色名稱常數。集中定義，避免在 [Authorize(Roles = "...")] 裡手打字串打錯。
/// </summary>
/// <remarks>
/// 權限分工：
/// - Owner（老闆）：所有門市、所有操作
/// - Manager（店長）：自己門市的食材增刪改查、出餐
/// - Staff（員工）：自己門市的食材查詢、出餐
/// </remarks>
public static class Roles
{
    public const string Owner = "Owner";
    public const string Manager = "Manager";
    public const string Staff = "Staff";

    /// <summary>可修改食材資料的角色（[Authorize] 的 Roles 以逗號分隔代表「任一即可」）</summary>
    public const string OwnerOrManager = Owner + "," + Manager;

    /// <summary>
    /// 三種角色都可以（例如出餐、收貨、登記損耗這些現場作業）：明確列出來，而不是只要求登入。
    /// 白名單：之後新增的角色（例如唯讀的稽核）預設不能扣庫存，和權限清單「不認得的角色沒有權限」一致
    /// </summary>
    public const string AnyStoreRole = Owner + "," + Manager + "," + Staff;
}
