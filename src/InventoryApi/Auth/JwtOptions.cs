using System.ComponentModel.DataAnnotations;

namespace InventoryApi.Auth;

/// <summary>
/// JWT 設定，對應設定檔的 "Jwt" 區段。
/// Issuer、Audience、有效時間放 appsettings.json；簽章金鑰 Key 屬於機密，
/// 開發時放 User Secrets，部署時放環境變數（Jwt__Key），不進版本控制。
/// </summary>
public class JwtOptions
{
    public const string SectionName = "Jwt";

    [Required]
    public string Issuer { get; set; } = "";

    [Required]
    public string Audience { get; set; } = "";

    // HMAC-SHA256 要求金鑰至少 256 位元（32 個字元）；太短的金鑰容易被暴力破解
    [Required, MinLength(32, ErrorMessage = "Jwt:Key 至少需要 32 個字元")]
    public string Key { get; set; } = "";

    [Range(1, 1440)]
    public int ExpiresMinutes { get; set; } = 60;
}
