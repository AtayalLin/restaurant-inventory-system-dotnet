using InventoryApi.Auth;
using InventoryApi.Data;
using InventoryApi.Models;
using InventoryApi.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
// 統一錯誤格式：搭配下方 UseStatusCodePages，讓 401、403 這類沒有內容的回應也輸出 ProblemDetails
builder.Services.AddProblemDetails();

// 註冊 EF Core，連線字串從 User Secrets 的 ConnectionStrings:Default 讀取
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("Default")));
// 註冊庫存服務；Scoped：每個 HTTP 請求建立一個實例，與 DbContext 的生命週期一致
builder.Services.AddScoped<InventoryService>();
builder.Services.AddScoped<ProductService>();         // 商品與配方管理（PR 2-1）
builder.Services.AddScoped<PurchaseOrderService>();   // 叫貨單（PR 2-2）
builder.Services.AddScoped<ApprovalPolicyService>();  // 核准規則（PR 2-3）
builder.Services.AddScoped<StockLevelService>();      // 庫存標準量（PR 2-3b）
builder.Services.AddScoped<GoodsReceiptService>();    // 收貨入庫（PR 2-4）
builder.Services.AddScoped<ReportService>();          // 營運報表（PR 2-5）
builder.Services.AddScoped<WasteService>();           // 損耗登記（PR 2-10）
builder.Services.AddScoped<InventoryCountService>();  // 盤點（PR 2-11）
builder.Services.AddScoped<FoodVarianceService>();    // 食材差異與期間結算（PR 2-12）
builder.Services.AddScoped<ProfitAndLossService>();   // 費用與損益表（PR 2-13）

// ---------- 認證：JWT ----------

// 綁定並驗證 Jwt 設定；ValidateOnStart：金鑰缺少或太短時，程式啟動就失敗並顯示原因，
// 而不是等到第一個人登入才出錯
builder.Services.AddOptions<JwtOptions>()
    .Bind(builder.Configuration.GetSection(JwtOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<TokenService>();
// ASP.NET Core 內建的密碼雜湊（PBKDF2 + 隨機 salt）；只用這個元件，不引入整套 Identity 資料表
builder.Services.AddSingleton<IPasswordHasher<AppUser>, PasswordHasher<AppUser>>();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

// 驗證參數透過 IOptions<JwtOptions> 延遲設定，而不是在這裡直接讀 builder.Configuration：
// 整合測試以 WebApplicationFactory 覆寫設定時，才能確保讀到的是覆寫後的金鑰
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<JwtOptions>>((bearer, jwtOptions) =>
    {
        var jwt = jwtOptions.Value;
        bearer.MapInboundClaims = false;   // 保留 "role"、"sub" 原名，不轉成冗長的 XML 命名空間格式
        bearer.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = TokenService.CreateSigningKey(jwt.Key),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),   // 預設容許 5 分鐘誤差，過期的 Token 仍可用太久
            RoleClaimType = AppClaims.Role,          // 讓 [Authorize(Roles = ...)] 讀取 "role"
            NameClaimType = AppClaims.Username,
        };
    });

// ---------- 授權 ----------

builder.Services.AddAuthorization(options =>
{
    // 預設全部 API 都要登入：之後新增的 Controller 若忘了加 [Authorize] 也不會意外公開。
    // 需要公開的端點（登入、API 文件）要明確標示 [AllowAnonymous]
    options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
});

// 健康檢查（階段 4）：容器平台與負載平衡器用 /health 判斷服務是否正常；會實際連到資料庫
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");

// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

var app = builder.Build();

// 啟動時套用資料庫遷移（階段 4）：只在設定開啟時執行（docker compose 一鍵啟動用）。
// 正式環境建議在部署流程中先執行遷移，不要讓多個執行個體同時遷移
if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();   // API 文件只在開發環境開放，且不需登入
}

// 前端（wwwroot，階段 2 收尾）：靜態檔案在授權之前處理，不需要登入就能載入登入頁；資料仍然要經過 API 的權限檢查
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseStatusCodePages();   // 將沒有內容的 4xx 回應（例如 401、403）補上 ProblemDetails
app.UseHttpsRedirection();

app.UseAuthentication();    // 解析 Token → 建立 User（必須在 UseAuthorization 之前）
app.UseAuthorization();     // 依 [Authorize] 與 FallbackPolicy 判斷是否放行

app.MapControllers();
app.MapHealthChecks("/health").AllowAnonymous();

app.Run();

/// <summary>讓整合測試的 WebApplicationFactory&lt;Program&gt; 能參考到這個進入點</summary>
public partial class Program;
