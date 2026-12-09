using System.Security.Claims;
using InventoryApi.Auth;
using InventoryApi.Data;
using InventoryApi.Dtos;
using InventoryApi.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Controllers;

/// <summary>登入與目前使用者資訊：/api/auth</summary>
[ApiController]
[Route("api/auth")]
public class AuthController(AppDbContext db, IPasswordHasher<AppUser> hasher, TokenService tokens, IConfiguration config) : ControllerBase
{
    // 帳號不存在時拿來比對的假雜湊，讓「帳號不存在」與「密碼錯誤」花費相近的時間（見 Login 註解）
    private static readonly string DummyHash =
        new PasswordHasher<AppUser>().HashPassword(new AppUser(), Guid.NewGuid().ToString());

    // POST /api/auth/login：驗證帳密，成功回傳 JWT
    [HttpPost("login")]
    [AllowAnonymous]   // 全域預設要求登入（見 Program.cs），登入 API 本身必須例外開放
    public async Task<ActionResult<LoginResponse>> Login(LoginRequest req)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Username == req.Username.Trim());

        // 帳號不存在時仍執行一次雜湊比對：PBKDF2 刻意設計得很慢（約數十毫秒），
        // 若帳號不存在就立刻回應，攻擊者可從回應時間差判斷「哪些帳號存在」
        var hash = user?.PasswordHash ?? DummyHash;
        var verified = hasher.VerifyHashedPassword(user ?? new AppUser(), hash, req.Password);

        // 兩種失敗回傳完全相同的訊息，同樣是為了不洩漏帳號是否存在
        if (user is null || verified == PasswordVerificationResult.Failed)
            return Problem(statusCode: 401, title: "帳號或密碼錯誤");

        // 示範帳號的密碼是公開的（README）：只在開發環境或明確開啟時可以登入（appsettings.json 預設關閉，
        // appsettings.Development.json 開啟）。停用時回相同的訊息，不透露「帳號存在但被停用」
        if (AppDbContext.DemoUsernames.Contains(user.Username) && !config.GetValue<bool>("DemoAccounts:Enabled"))
            return Problem(statusCode: 401, title: "帳號或密碼錯誤");

        var (token, expiresAt) = tokens.CreateToken(user);
        return new LoginResponse(token, expiresAt, user.Username, user.Role, user.StoreId, await PermissionsForAsync(user.Role));
    }

    // GET /api/auth/me：回傳 Token 內的身分資訊，前端用來決定顯示哪些選單
    [HttpGet("me")]
    public async Task<ActionResult<CurrentUserResponse>> Me()
    {
        var role = User.FindFirstValue(AppClaims.Role)!;
        return new CurrentUserResponse(
            int.Parse(User.FindFirstValue(AppClaims.UserId)!),
            User.FindFirstValue(AppClaims.Username)!,
            role,
            User.GetStoreScope(),
            await PermissionsForAsync(role));
    }

    /// <summary>權限清單依角色與「目前的」系統設定計算（老闆能不能建單、收貨取決於設定）</summary>
    /// <remarks>只有老闆的權限和設定有關：店長、員工不讀設定，登入就不會因為設定表查詢失敗而受影響</remarks>
    private async Task<IReadOnlyList<string>> PermissionsForAsync(string role) =>
        Permissions.For(role, role == Roles.Owner && (await db.GetSystemSettingAsync()).OwnerCanCreatePurchaseOrders);
}
