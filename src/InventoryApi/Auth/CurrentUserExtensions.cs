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
}
