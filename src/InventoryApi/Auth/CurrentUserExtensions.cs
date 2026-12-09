using System.Security.Claims;

namespace InventoryApi.Auth;

/// <summary>從已驗證的 Token（ClaimsPrincipal）取出權限判斷需要的資訊</summary>
public static class CurrentUserExtensions
{
    /// <summary>
    /// 目前使用者可存取的門市範圍：
    /// 回傳 null 代表不限門市（老闆）；回傳數字代表只能存取該門市（店長、員工）。
    /// </summary>
    /// <remarks>
    /// 門市一律從 Token 讀取，不使用前端傳入的 storeId，避免店長改參數就能看到別家店。
    /// 非老闆卻沒有門市 Claim 屬於異常 Token，直接丟出例外（回 500），
    /// 而不是當成「不限門市」放行——寧可失敗，也不要權限擴大。
    /// </remarks>
    public static int? GetStoreScope(this ClaimsPrincipal user)
    {
        if (user.IsInRole(Roles.Owner))
            return null;

        var value = user.FindFirstValue(AppClaims.StoreId);
        return int.TryParse(value, out var storeId)
            ? storeId
            : throw new InvalidOperationException("Token 缺少門市資訊，拒絕以不限門市的權限處理");
    }

    /// <summary>
    /// 能否看到成本資訊（食材單價、叫貨金額）：老闆與店長可以，員工不行。
    /// 採白名單：之後新增的角色預設看不到（設計文件第 2 節：員工只看營運資訊）
    /// </summary>
    public static bool CanSeeCosts(this ClaimsPrincipal user) =>
        user.IsInRole(Roles.Owner) || user.IsInRole(Roles.Manager);

    /// <summary>
    /// 能否檢視盤點差異（系統數量）：老闆與店長（確認盤點的人）。其他人是「盤點的人」，
    /// 盲盤期間看不到盤點單上食材的庫存（PR 2-11，設計文件 3.9）。白名單：新角色預設看不到。
    /// 店長也可以盤點，但店長本來就要看庫存叫貨，不對店長隱藏；店長盤點又確認時會標記，
    /// 開啟「盤點與確認分開」（連鎖預設）後就不能自己確認
    /// </summary>
    public static bool CanReviewInventoryCounts(this ClaimsPrincipal user) =>
        user.IsInRole(Roles.Owner) || user.IsInRole(Roles.Manager);

    /// <summary>目前使用者的 Id（JWT 的 sub），用於記錄「誰建立、誰核准」等操作者</summary>
    /// <remarks>與 GetStoreScope 相同：Token 缺少使用者 Id 屬於異常，直接丟出例外，不記錄成錯誤的操作者</remarks>
    public static int GetUserId(this ClaimsPrincipal user) =>
        int.TryParse(user.FindFirstValue(AppClaims.UserId), out var userId)
            ? userId
            : throw new InvalidOperationException("Token 缺少使用者 Id");
}
