using System.ComponentModel.DataAnnotations;

namespace InventoryApi.Dtos;

/// <summary>登入請求</summary>
public class LoginRequest
{
    [Required(ErrorMessage = "請輸入帳號"), MaxLength(50)]
    public string Username { get; set; } = "";

    [Required(ErrorMessage = "請輸入密碼"), MaxLength(100)]
    public string Password { get; set; } = "";
}

/// <summary>登入成功的回應；前端之後每個請求帶上 Authorization: Bearer {AccessToken}</summary>
/// <param name="Permissions">這個人能做什麼（見 Auth/Permissions）：前端依此顯示區塊與按鈕，真正的檢查仍在每支 API</param>
public record LoginResponse(string AccessToken, DateTime ExpiresAt, string Username, string Role, int? StoreId,
    IReadOnlyList<string> Permissions);

/// <summary>GET /api/auth/me 的回應：前端依此決定要顯示哪些選單</summary>
/// <param name="Permissions">
/// 依「目前的」系統設定計算：老闆關閉「老闆可以建單」後，不用重新登入，重新查詢這支 API 就會更新
/// </param>
public record CurrentUserResponse(int Id, string Username, string Role, int? StoreId, IReadOnlyList<string> Permissions);
