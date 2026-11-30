using System.Security.Claims;
using System.Text;
using InventoryApi.Models;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace InventoryApi.Auth;

/// <summary>簽發 JWT；登入 API 驗證帳密成功後呼叫</summary>
public class TokenService(IOptions<JwtOptions> options, TimeProvider clock)
{
    private readonly JwtOptions _jwt = options.Value;

    /// <summary>為使用者產生 Access Token，回傳 Token 字串與到期時間（UTC）</summary>
    public (string Token, DateTime ExpiresAt) CreateToken(AppUser user)
    {
        var now = clock.GetUtcNow().UtcDateTime;   // 透過 TimeProvider 取得時間，測試時可替換
        var expiresAt = now.AddMinutes(_jwt.ExpiresMinutes);

        var claims = new List<Claim>
        {
            new(AppClaims.UserId, user.Id.ToString()),
            new(AppClaims.Username, user.Username),
            new(AppClaims.Role, user.Role),
        };
        // 老闆沒有門市；店長與員工的門市寫進 Token，之後的請求以此為準
        if (user.StoreId is int storeId)
            claims.Add(new(AppClaims.StoreId, storeId.ToString()));

        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Issuer = _jwt.Issuer,
            Audience = _jwt.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = expiresAt,
            SigningCredentials = new SigningCredentials(CreateSigningKey(_jwt.Key), SecurityAlgorithms.HmacSha256),
        };

        // JsonWebTokenHandler 是 .NET 8 之後建議的實作，比舊的 JwtSecurityTokenHandler 快
        return (new JsonWebTokenHandler().CreateToken(descriptor), expiresAt);
    }

    /// <summary>簽發與驗證共用同一個金鑰建立方式（Program.cs 設定驗證時也呼叫這裡）</summary>
    public static SymmetricSecurityKey CreateSigningKey(string key) => new(Encoding.UTF8.GetBytes(key));
}
