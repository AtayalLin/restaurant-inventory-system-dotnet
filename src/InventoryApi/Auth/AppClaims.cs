namespace InventoryApi.Auth;

/// <summary>
/// JWT 內使用的 Claim 名稱。簽發（TokenService）與讀取（CurrentUserExtensions）共用，
/// 確保兩邊的名稱一致。使用 JWT 標準的短名稱，Token 較小、其他語言的服務也容易解析。
/// </summary>
public static class AppClaims
{
    public const string UserId = "sub";        // JWT 標準：主體（使用者 Id）
    public const string Username = "name";
    public const string Role = "role";
    public const string StoreId = "store_id";  // 自訂：所屬門市；老闆沒有這個 Claim
}
