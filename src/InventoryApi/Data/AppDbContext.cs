using InventoryApi.Auth;
using InventoryApi.Models;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Data;

/// <summary>資料庫入口：每個 DbSet 對應一張資料表</summary>
public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Store> Stores => Set<Store>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<Ingredient> Ingredients => Set<Ingredient>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<RecipeItem> RecipeItems => Set<RecipeItem>();
    public DbSet<StockLog> StockLogs => Set<StockLog>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // 配方仍在使用的食材不可刪除（預設是 CASCADE，會把配方一起刪掉，風險太高）
        modelBuilder.Entity<RecipeItem>()
            .HasOne(r => r.Ingredient)
            .WithMany()
            .HasForeignKey(r => r.IngredientId)
            .OnDelete(DeleteBehavior.Restrict);

        // 同一家門市內食材名稱不可重複；不同門市可以各有一筆「高麗菜」
        modelBuilder.Entity<Ingredient>().HasIndex(i => new { i.StoreId, i.Name }).IsUnique();

        // 同一個商品的配方裡，同一種食材只能出現一次
        modelBuilder.Entity<RecipeItem>()
            .HasIndex(r => new { r.ProductId, r.IngredientId }).IsUnique();

        // ---------- 門市與使用者 ----------

        // 食材、商品、使用者都指向門市；一律 Restrict，避免刪除門市時連帶刪光整家店的資料
        modelBuilder.Entity<Ingredient>()
            .HasOne<Store>().WithMany().HasForeignKey(i => i.StoreId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Product>()
            .HasOne<Store>().WithMany().HasForeignKey(p => p.StoreId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<AppUser>(user =>
        {
            user.ToTable("Users", t =>
            {
                // 資料庫層的業務規則：只有老闆可以不屬於任何門市。
                // 即使未來有人繞過 API 直接寫資料庫，也無法建立「沒有門市的店長」
                t.HasCheckConstraint("CK_Users_StoreRequiredUnlessOwner",
                    $"[Role] = '{Roles.Owner}' OR [StoreId] IS NOT NULL");
                // 角色只能是三種之一，避免打錯字造成「誰都不是」的帳號
                t.HasCheckConstraint("CK_Users_Role",
                    $"[Role] IN ('{Roles.Owner}', '{Roles.Manager}', '{Roles.Staff}')");
            });
            user.HasIndex(u => u.Username).IsUnique();
            user.HasOne<Store>().WithMany().HasForeignKey(u => u.StoreId).OnDelete(DeleteBehavior.Restrict);
        });

        // ---------- 種子資料：建表時一併寫入，方便直接測試 API ----------

        modelBuilder.Entity<Store>().HasData(
            new Store { Id = 1, Name = "高雄總店" },
            new Store { Id = 2, Name = "左營店" });

        // 左營店的種子資料 Id 從 101 開始：既有的開發資料庫可能已用 API 新增過 Id 4、5…
        // （例如 InventoryApi.http 的「新增雞蛋」），若沿用小號碼，套用遷移時會主鍵衝突
        modelBuilder.Entity<Ingredient>().HasData(
            new Ingredient { Id = 1,   StoreId = 1, Name = "高麗菜", Unit = "g",  Stock = 5000, SafetyStock = 1000, MinOrderQty = 3000 },
            new Ingredient { Id = 2,   StoreId = 1, Name = "豬肉片", Unit = "g",  Stock = 3000, SafetyStock = 800,  MinOrderQty = 2000 },
            new Ingredient { Id = 3,   StoreId = 1, Name = "白飯",   Unit = "g",  Stock = 8000, SafetyStock = 2000, MinOrderQty = 5000 },
            new Ingredient { Id = 101, StoreId = 2, Name = "雞蛋",   Unit = "顆", Stock = 200,  SafetyStock = 50,   MinOrderQty = 100 });

        modelBuilder.Entity<Product>().HasData(
            new Product { Id = 1,   StoreId = 1, Name = "高麗菜炒肉飯", Price = 120 },
            new Product { Id = 101, StoreId = 2, Name = "荷包蛋",       Price = 20 });

        modelBuilder.Entity<RecipeItem>().HasData(
            new RecipeItem { Id = 1,   ProductId = 1,   IngredientId = 1,   Quantity = 150 },
            new RecipeItem { Id = 2,   ProductId = 1,   IngredientId = 2,   Quantity = 100 },
            new RecipeItem { Id = 3,   ProductId = 1,   IngredientId = 3,   Quantity = 250 },
            new RecipeItem { Id = 101, ProductId = 101, IngredientId = 101, Quantity = 1 });

        // 示範帳號，密碼皆為 Demo@1234（README 有說明）。
        // HasData 需要固定值，因此存的是預先產生的 PBKDF2 雜湊，不是明碼。
        modelBuilder.Entity<AppUser>().HasData(
            new AppUser { Id = 1, Username = "boss",     Role = Roles.Owner,   StoreId = null,
                PasswordHash = "AQAAAAIAAYagAAAAEOUO7TmVeTIYtr8nizPbEUoC7R3gdOCbRWPFDo7UWWFPsgfPfU/bOwJ0oTGfDUOB6A==" },
            new AppUser { Id = 2, Username = "manager1", Role = Roles.Manager, StoreId = 1,
                PasswordHash = "AQAAAAIAAYagAAAAEAmAktzpeFdv+NYER8AYGIvgNrAYv+jsQUKPOYAeqeWXWtK+kMjoLgj0PPvYeT+XDQ==" },
            new AppUser { Id = 3, Username = "staff1",   Role = Roles.Staff,   StoreId = 1,
                PasswordHash = "AQAAAAIAAYagAAAAEBlALaW5bQ8FbnCHt7ZXlKcthxZTIA6ShYHyhYAMDbAc1Soy/FuoUL806FQFJSN1ag==" },
            new AppUser { Id = 4, Username = "manager2", Role = Roles.Manager, StoreId = 2,
                PasswordHash = "AQAAAAIAAYagAAAAEGQYVxFOQD9mFcm0vHsoFMRF7HqbpYEVJLmd7QqXuvKKnmnl6sVaUZSuLZkOdx6iGw==" });
    }
}
