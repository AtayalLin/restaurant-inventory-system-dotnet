using System.ComponentModel.DataAnnotations;

namespace InventoryApi.Models;

/// <summary>
/// 系統使用者。登入成功後，Id、Role、StoreId 會寫進 JWT，
/// 之後每個請求的權限判斷都以 Token 內容為準，不信任前端傳入的值。
/// </summary>
public class AppUser
{
    public int Id { get; set; }

    [MaxLength(50)]
    public string Username { get; set; } = "";

    // 只存 PBKDF2 雜湊（含 salt 與演算法版本），永遠不存明碼
    [MaxLength(200)]
    public string PasswordHash { get; set; } = "";

    [MaxLength(20)]
    public string Role { get; set; } = "";    // 值必須是 Roles 類別中的常數

    // 老闆可管理所有門市，因此為 null；店長、員工必須屬於某家門市
    // （資料庫另有 CHECK 條件約束保證這條規則）
    public int? StoreId { get; set; }
}
