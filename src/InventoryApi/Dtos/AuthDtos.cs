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
public record LoginResponse(string AccessToken, DateTime ExpiresAt, string Username, string Role, int? StoreId);

/// <summary>GET /api/auth/me 的回應：前端依此決定要顯示哪些選單</summary>
public record CurrentUserResponse(int Id, string Username, string Role, int? StoreId);
