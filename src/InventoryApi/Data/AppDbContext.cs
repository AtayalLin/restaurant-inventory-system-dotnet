using InventoryApi.Auth;
using InventoryApi.Models;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Data;

/// <summary>資料庫入口：每個 DbSet 對應一張資料表</summary>
public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    // 程式需要辨認的約束名稱（搭配 DbErrors.IsViolationOf）。
    // 在下方以 HasConstraintName / HasDatabaseName 明確綁定，名稱改動時兩邊會一起改
    public const string FkServeRecordProduct = "FK_ServeRecords_Products_ProductId";
    public const string UxProductStoreName = "IX_Products_StoreId_Name";
    public const string FkRecipeItemIngredient = "FK_RecipeItems_Ingredients_IngredientId";
    public const string FkRecipeItemProduct = "FK_RecipeItems_Products_ProductId";
    public const string UxIngredientStoreName = "IX_Ingredients_StoreId_Name";
    public const string UxRecipeItemProductIngredient = "IX_RecipeItems_ProductId_IngredientId";
    public const string FkPurchaseOrderLineIngredient = "FK_PurchaseOrderLines_Ingredients_IngredientId";
    public const string UxPurchaseOrderLineIngredient = "IX_PurchaseOrderLines_PurchaseOrderId_IngredientId";
    public const string UxStockLogRequest = "UX_StockLogs_RequestId";
    public const string UxOpenInventoryCountPerStore = "UX_InventoryCounts_StoreId_Open";
    public const string UxPeriodClosing = "UX_PeriodClosings_StoreId_PeriodStart";

    /// <summary>種子資料的示範帳號（密碼公開）：正式環境預設不能登入，見 AuthController.Login</summary>
    public static readonly IReadOnlySet<string> DemoUsernames = new HashSet<string> { "boss", "manager1", "staff1", "manager2" };
    public const string FkInventoryCountLineIngredient = "FK_InventoryCountLines_Ingredients_IngredientId";
    public const string UxDefaultPolicyPerStore = "IX_StoreApprovalPolicies_StoreId_Default";
    public const string FkCampaignItemIngredient = "FK_StockLevelCampaignItems_Ingredients_IngredientId";
    public const string FkCampaignItemCampaign = "FK_StockLevelCampaignItems_StockLevelCampaigns_CampaignId";
    public const string FkChangeLogCampaign = "FK_StockLevelChangeLogs_StockLevelCampaigns_CampaignId";
    public const string FkChangeLogIngredient = "FK_StockLevelChangeLogs_Ingredients_IngredientId";
    public const string UxCampaignItemIngredient = "IX_StockLevelCampaignItems_CampaignId_IngredientId";

    public DbSet<Store> Stores => Set<Store>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<Ingredient> Ingredients => Set<Ingredient>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<RecipeItem> RecipeItems => Set<RecipeItem>();
    public DbSet<StockLog> StockLogs => Set<StockLog>();
    public DbSet<ServeRecord> ServeRecords => Set<ServeRecord>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PurchaseOrderLine> PurchaseOrderLines => Set<PurchaseOrderLine>();
    public DbSet<StoreApprovalPolicy> ApprovalPolicies => Set<StoreApprovalPolicy>();
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();
    public DbSet<StockLevelCampaign> StockLevelCampaigns => Set<StockLevelCampaign>();
    public DbSet<StockLevelCampaignItem> StockLevelCampaignItems => Set<StockLevelCampaignItem>();
    public DbSet<StockLevelChangeLog> StockLevelChangeLogs => Set<StockLevelChangeLog>();
    public DbSet<GoodsReceipt> GoodsReceipts => Set<GoodsReceipt>();
    public DbSet<GoodsReceiptLine> GoodsReceiptLines => Set<GoodsReceiptLine>();
    public DbSet<InventoryCount> InventoryCounts => Set<InventoryCount>();
    public DbSet<InventoryCountLine> InventoryCountLines => Set<InventoryCountLine>();
    public DbSet<InventoryCountParticipant> InventoryCountParticipants => Set<InventoryCountParticipant>();
    public DbSet<PeriodClosing> PeriodClosings => Set<PeriodClosing>();
    public DbSet<PeriodExpense> PeriodExpenses => Set<PeriodExpense>();

    /// <summary>
    /// 讀取系統設定（只有一筆）。那一筆萬一不存在（例如被誤刪），採用模型的預設值，
    /// 而不是讓建單、收貨、登入都變成 500。建單、收貨、系統設定、權限清單共用這個方法，判斷才會一致
    /// </summary>
    public async Task<SystemSetting> GetSystemSettingAsync() =>
        await SystemSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Id == SystemSetting.SingletonId)
        ?? new SystemSetting();

    /// <summary>全域慣例：所有 DateTime（含 DateTime?）欄位一律以 UTC 讀寫，API 輸出的時間才會帶「Z」</summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // ---------- 商品（PR 2-1） ----------

        modelBuilder.Entity<Product>(product =>
        {
            // 列舉存成字串而不是 0、1：直接查資料表或寫報表 SQL 時看得懂
            product.Property(p => p.Source).HasConversion<string>().HasMaxLength(20);

            // 資料庫層再擋一次：來源只能是兩種之一（沿用 Users 角色欄位的做法）
            product.ToTable(t => t.HasCheckConstraint("CK_Products_Source",
                $"[Source] IN ('{ProductSource.Headquarters}', '{ProductSource.StoreExclusive}')"));

            // 同一家門市內商品名稱不可重複（與食材相同的規則）
            product.HasIndex(p => new { p.StoreId, p.Name }).IsUnique().HasDatabaseName(UxProductStoreName);

            // 商品 → 配方項目：維持預設的 CASCADE（刪除商品時一併刪除配方），這裡只是明確綁定約束名稱
            product.HasMany(p => p.Recipe).WithOne().HasForeignKey(r => r.ProductId)
                .HasConstraintName(FkRecipeItemProduct);
        });

        // 出餐紀錄指向商品與門市：Restrict，有出餐紀錄的商品無法被刪除（程式會先檢查並回 409）
        modelBuilder.Entity<ServeRecord>(record =>
        {
            record.HasOne<Product>().WithMany().HasForeignKey(r => r.ProductId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName(FkServeRecordProduct);
            record.HasOne<Store>().WithMany().HasForeignKey(r => r.StoreId).OnDelete(DeleteBehavior.Restrict);

            // ---------- 報表索引（PR 2-7，加索引前後的執行計畫比較見 docs/2-7-報表索引.md） ----------
            // 單一門市的報表（每日快報、商品排行）：依「門市＋時間範圍」直接找到需要的資料（Index Seek），不掃描整張表。
            // INCLUDE 把報表要用的欄位一起放進索引（涵蓋索引），不必再回到資料表讀取每一筆。
            // 這個索引以 StoreId 開頭，也取代了原本外鍵用的 StoreId 索引（EF Core 不會再另外建立）
            record.HasIndex(r => new { r.StoreId, r.CreatedAt })
                .IncludeProperties(r => new { r.ProductId, r.Quantity, r.UnitPrice, r.UnitCost });
            // 老闆看全部門市的報表（每日快報、門市比較、商品排行）：只依時間範圍篩選，需要以 CreatedAt 開頭的索引
            record.HasIndex(r => r.CreatedAt)
                .IncludeProperties(r => new { r.StoreId, r.ProductId, r.Quantity, r.UnitPrice, r.UnitCost });
        });

        // ---------- 叫貨單（PR 2-2） ----------

        modelBuilder.Entity<PurchaseOrder>(order =>
        {
            order.Property(o => o.Status).HasConversion<string>().HasMaxLength(20);

            // 資料庫層再擋一次：狀態只能是列舉中的值（由列舉自動產生，新增狀態時不會漏改）
            var statuses = string.Join(", ", Enum.GetNames<PurchaseOrderStatus>().Select(s => $"'{s}'"));
            order.ToTable(t => t.HasCheckConstraint("CK_PurchaseOrders_Status", $"[Status] IN ({statuses})"));

            // 門市與四個「操作者」都用 Restrict：叫貨單是採購紀錄，不能因為刪除門市或帳號而消失
            order.HasOne<Store>().WithMany().HasForeignKey(o => o.StoreId).OnDelete(DeleteBehavior.Restrict);
            order.HasOne(o => o.CreatedBy).WithMany().HasForeignKey(o => o.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
            order.HasOne(o => o.UpdatedBy).WithMany().HasForeignKey(o => o.UpdatedByUserId).OnDelete(DeleteBehavior.Restrict);
            order.HasOne(o => o.ApprovedBy).WithMany().HasForeignKey(o => o.ApprovedByUserId).OnDelete(DeleteBehavior.Restrict);
            order.HasOne(o => o.CancelledBy).WithMany().HasForeignKey(o => o.CancelledByUserId).OnDelete(DeleteBehavior.Restrict);

            // 叫貨單 → 品項：CASCADE（品項不會脫離叫貨單單獨存在；叫貨單本身沒有刪除功能，只能取消）
            order.HasMany(o => o.Lines).WithOne().HasForeignKey(l => l.PurchaseOrderId);

            // 最常見的查詢是「某門市待核准的單」；StoreId 是第一欄，外鍵查詢也能使用這個索引
            order.HasIndex(o => new { o.StoreId, o.Status });

            // 本週累計（防拆單）依「門市＋最後送出時間」查範圍；這個查詢在門市鎖裡執行，必須走索引（PR 2-3）
            order.HasIndex(o => new { o.StoreId, o.SubmittedAt });

            // 核准層級（PR 2-3）：存成字串並以 CHECK 約束限定兩種值
            order.Property(o => o.ApprovalLevel).HasConversion<string>().HasMaxLength(20);
            order.ToTable(t => t.HasCheckConstraint("CK_PurchaseOrders_ApprovalLevel",
                $"[ApprovalLevel] IN ('{ApprovalLevel.Manager}', '{ApprovalLevel.Owner}')"));

            // 套用的規則：規則採軟刪除（見 StoreApprovalPolicy.DeletedAt），永遠不會真的刪除，所以用 Restrict
            order.HasOne<StoreApprovalPolicy>().WithMany().HasForeignKey(o => o.AppliedPolicyId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // ---------- 核准規則與系統設定（PR 2-3） ----------

        modelBuilder.Entity<StoreApprovalPolicy>(policy =>
        {
            policy.ToTable("StoreApprovalPolicies", t =>
            {
                // 資料庫層再擋一次：起訖日期要嘛都沒有（平常規則），要嘛都有且開始不晚於結束
                t.HasCheckConstraint("CK_StoreApprovalPolicies_Period",
                    "([StartDate] IS NULL AND [EndDate] IS NULL) OR " +
                    "([StartDate] IS NOT NULL AND [EndDate] IS NOT NULL AND [StartDate] <= [EndDate])");
                t.HasCheckConstraint("CK_StoreApprovalPolicies_Amounts",
                    "[MaxOrderAmount] >= 0 AND ([MaxWeeklyAmount] IS NULL OR [MaxWeeklyAmount] >= [MaxOrderAmount])");
                t.HasCheckConstraint("CK_StoreApprovalPolicies_Tolerance",
                    "[OverReceiptTolerancePercent] BETWEEN 0 AND 100");
            });

            policy.HasOne<Store>().WithMany().HasForeignKey(p => p.StoreId).OnDelete(DeleteBehavior.Restrict);
            policy.HasOne<AppUser>().WithMany().HasForeignKey(p => p.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
            policy.HasOne<AppUser>().WithMany().HasForeignKey(p => p.UpdatedByUserId).OnDelete(DeleteBehavior.Restrict);
            policy.HasOne<AppUser>().WithMany().HasForeignKey(p => p.DeletedByUserId).OnDelete(DeleteBehavior.Restrict);

            // 軟刪除：所有查詢自動排除已刪除的規則（全域查詢篩選），不會有哪個查詢忘了加條件
            policy.HasQueryFilter(p => p.DeletedAt == null);

            // 每家門市最多一條「有效的」平常規則：篩選索引只涵蓋沒有期間、也沒被刪除的資料列，資料庫層保證不會出現兩條。
            // （活動期間不重疊無法用索引表達，由程式在門市鎖內檢查，見 ApprovalPolicyService）
            policy.HasIndex(p => p.StoreId).IsUnique()
                .HasFilter("[StartDate] IS NULL AND [DeletedAt] IS NULL").HasDatabaseName(UxDefaultPolicyPerStore);

            // 建單時要查「這家門市的所有規則（含活動規則）」；上面的篩選索引只涵蓋平常規則，用不到，另外建一般索引
            policy.HasIndex(p => new { p.StoreId, p.StartDate });
        });

        modelBuilder.Entity<SystemSetting>(setting =>
        {
            setting.HasOne<AppUser>().WithMany().HasForeignKey(s => s.UpdatedByUserId).OnDelete(DeleteBehavior.Restrict);

            // 規模、業態、報表期間（PR 2-9）：以文字存放，資料庫看得懂；CHECK 約束擋下程式以外的錯誤值
            setting.Property(s => s.Scale).HasConversion<string>().HasMaxLength(20);
            setting.Property(s => s.BusinessType).HasConversion<string>().HasMaxLength(20);
            setting.Property(s => s.ReportingPeriod).HasConversion<string>().HasMaxLength(20);
            setting.ToTable(t =>
            {
                t.HasCheckConstraint("CK_SystemSettings_Scale",
                    $"[Scale] IN ({string.Join(", ", Enum.GetNames<RestaurantScale>().Select(n => $"'{n}'"))})");
                t.HasCheckConstraint("CK_SystemSettings_BusinessType",
                    $"[BusinessType] IN ({string.Join(", ", Enum.GetNames<BusinessType>().Select(n => $"'{n}'"))})");
                t.HasCheckConstraint("CK_SystemSettings_ReportingPeriod",
                    $"[ReportingPeriod] IN ({string.Join(", ", Enum.GetNames<ReportingPeriodType>().Select(n => $"'{n}'"))})");
                // 13 期一定要有起始日（程式先回 400）
                t.HasCheckConstraint("CK_SystemSettings_PeriodAnchor",
                    $"[ReportingPeriod] <> '{nameof(ReportingPeriodType.FourWeekPeriods)}' OR [PeriodAnchorDate] IS NOT NULL");
                t.HasCheckConstraint("CK_SystemSettings_Targets",
                    "[TargetFoodCostPercent] BETWEEN 0 AND 100 AND [TargetLaborCostPercent] BETWEEN 0 AND 100");
                t.HasCheckConstraint("CK_SystemSettings_CountVariance", "[CountVarianceApprovalPercent] BETWEEN 0 AND 100");
                t.HasCheckConstraint("CK_SystemSettings_FoodVarianceAlert", "[FoodVarianceAlertPercent] BETWEEN 0 AND 100");
            });

            // 預設值以「單店的小餐廳不用改任何設定就能使用」為原則（設計文件 3.7）。
            // 每個欄位都寫死，不依賴模型的初始值：之後調整初始值時，EF Core 不會產生 UpdateData，
            // 把正式環境裡老闆已經改過的設定蓋回預設。這裡的值不要改。
            // 要改預設請同時改 RestaurantPresets 與 SystemSetting 的初始值（設定那一筆不存在時用初始值）；
            // 兩者一致由單元測試「模型的初始值就是單店正餐的建議值」保證
            setting.HasData(new SystemSetting
            {
                Id = SystemSetting.SingletonId,
                Scale = RestaurantScale.SingleStore,
                BusinessType = BusinessType.FullService,
                OwnerCanCreatePurchaseOrders = true,
                ReportingPeriod = ReportingPeriodType.CalendarMonth,
                PeriodAnchorDate = null,
                TargetFoodCostPercent = 30m,
                TargetLaborCostPercent = 30m,
                RequireSeparateCountConfirmer = false,
                CountVarianceApprovalPercent = 0m,
                FoodVarianceAlertPercent = 0m,
                RequireFullCountToClose = false,
            });
        });

        // ---------- 庫存標準量（PR 2-3b） ----------

        // 最大庫存量 0＝未設定；有設定時不可小於安全庫存（程式先回 400，這裡是資料庫層的防線）
        modelBuilder.Entity<Ingredient>().ToTable(t => t.HasCheckConstraint("CK_Ingredients_MaxStockQty",
            "[MaxStockQty] = 0 OR [MaxStockQty] >= [SafetyStock]"));

        modelBuilder.Entity<StockLevelCampaign>(campaign =>
        {
            campaign.ToTable(t => t.HasCheckConstraint("CK_StockLevelCampaigns_Period", "[StartDate] <= [EndDate]"));

            campaign.HasOne(c => c.Store).WithMany().HasForeignKey(c => c.StoreId).OnDelete(DeleteBehavior.Restrict);
            campaign.HasOne(c => c.CreatedBy).WithMany().HasForeignKey(c => c.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
            campaign.HasOne(c => c.UpdatedBy).WithMany().HasForeignKey(c => c.UpdatedByUserId).OnDelete(DeleteBehavior.Restrict);

            // 刪除活動時一併刪除活動中的食材設定（刪除前的內容已寫進修改紀錄）
            campaign.HasMany(c => c.Items).WithOne(i => i.Campaign).HasForeignKey(i => i.CampaignId)
                .OnDelete(DeleteBehavior.Cascade).HasConstraintName(FkCampaignItemCampaign);

            // 查詢「這家門市今天有效的活動」與檢查期間重疊時使用
            campaign.HasIndex(c => new { c.StoreId, c.StartDate });
        });

        modelBuilder.Entity<StockLevelCampaignItem>(item =>
        {
            item.ToTable(t => t.HasCheckConstraint("CK_StockLevelCampaignItems_Levels",
                "[SafetyStock] >= 0 AND [MaxStockQty] > 0 AND [MaxStockQty] >= [SafetyStock]"));

            // 用於庫存活動的食材不可刪除（程式會先檢查並回 409，外鍵是第二道防線）
            item.HasOne(i => i.Ingredient).WithMany().HasForeignKey(i => i.IngredientId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName(FkCampaignItemIngredient);

            // 同一個活動裡，同一種食材只能出現一次
            item.HasIndex(i => new { i.CampaignId, i.IngredientId }).IsUnique().HasDatabaseName(UxCampaignItemIngredient);
        });

        modelBuilder.Entity<StockLevelChangeLog>(log =>
        {
            log.Property(l => l.Action).HasConversion<string>().HasMaxLength(30);
            var actions = string.Join(", ", Enum.GetNames<StockLevelChangeAction>().Select(a => $"'{a}'"));
            log.ToTable(t => t.HasCheckConstraint("CK_StockLevelChangeLogs_Action", $"[Action] IN ({actions})"));

            // 紀錄要比食材和活動活得久：食材或活動刪除時，外鍵設為 null，名稱另外存了一份，紀錄仍然看得懂
            log.HasOne(l => l.Ingredient).WithMany().HasForeignKey(l => l.IngredientId).OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName(FkChangeLogIngredient);
            log.HasOne(l => l.Campaign).WithMany().HasForeignKey(l => l.CampaignId).OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName(FkChangeLogCampaign);
            log.HasOne<Store>().WithMany().HasForeignKey(l => l.StoreId).OnDelete(DeleteBehavior.Restrict);
            log.HasOne(l => l.ChangedBy).WithMany().HasForeignKey(l => l.ChangedByUserId).OnDelete(DeleteBehavior.Restrict);

            // 查詢某項食材的修改紀錄（新的在前）
            log.HasIndex(l => new { l.IngredientId, l.ChangedAt });
            log.HasIndex(l => new { l.StoreId, l.ChangedAt });
        });

        // ---------- 收貨入庫（PR 2-4） ----------

        modelBuilder.Entity<PurchaseOrder>(order =>
        {
            order.HasOne(o => o.ClosedBy).WithMany().HasForeignKey(o => o.ClosedByUserId).OnDelete(DeleteBehavior.Restrict);
            order.ToTable(t => t.HasCheckConstraint("CK_PurchaseOrders_Tolerance", "[OverReceiptTolerancePercent] BETWEEN 0 AND 100"));
            // 核准者當時的角色（PR 2-5b）：只能是老闆或店長，未核准時為 null
            order.ToTable(t => t.HasCheckConstraint("CK_PurchaseOrders_ApprovedByRole",
                $"[ApprovedByRole] IS NULL OR [ApprovedByRole] IN ('{Roles.Owner}', '{Roles.Manager}')"));
        });

        modelBuilder.Entity<GoodsReceipt>(receipt =>
        {
            // 收貨單是驗收紀錄：叫貨單、門市、收貨者都不能因為刪除而讓它消失
            receipt.HasOne<PurchaseOrder>().WithMany().HasForeignKey(r => r.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
            receipt.HasOne<Store>().WithMany().HasForeignKey(r => r.StoreId).OnDelete(DeleteBehavior.Restrict);
            receipt.HasOne(r => r.ReceivedBy).WithMany().HasForeignKey(r => r.ReceivedByUserId).OnDelete(DeleteBehavior.Restrict);
            receipt.HasMany(r => r.Lines).WithOne().HasForeignKey(l => l.GoodsReceiptId).OnDelete(DeleteBehavior.Cascade);
            receipt.HasIndex(r => new { r.PurchaseOrderId, r.ReceivedAt });
            // 報表（每日快報的進貨金額、收貨稽核、門市比較）依「門市＋收貨時間」篩選（PR 2-7）；取代原本外鍵用的 StoreId 索引
            receipt.HasIndex(r => new { r.StoreId, r.ReceivedAt }).IncludeProperties(r => r.PurchaseOrderId);
        });

        modelBuilder.Entity<GoodsReceiptLine>(line =>
        {
            line.HasOne(l => l.Ingredient).WithMany().HasForeignKey(l => l.IngredientId).OnDelete(DeleteBehavior.Restrict);
            // 外鍵用的 GoodsReceiptId 索引加上報表要用的欄位（PR 2-7）：計算進貨金額、拒收統計時，
            // 從收貨單找到品項後不必再回到資料表讀取每一筆（否則 SQL Server 會判斷掃描整張表比較便宜）
            line.HasIndex(l => l.GoodsReceiptId).IncludeProperties(l => new { l.IngredientId, l.AcceptedQty, l.RejectedQty });
            // 數量的資料庫防線：不可為負、不可都是 0；有拒收就要有原因（程式先回 400）
            line.ToTable(t =>
            {
                t.HasCheckConstraint("CK_GoodsReceiptLines_Qty",
                    "[AcceptedQty] >= 0 AND [RejectedQty] >= 0 AND [AcceptedQty] + [RejectedQty] > 0");
                t.HasCheckConstraint("CK_GoodsReceiptLines_RejectReason",
                    "[RejectedQty] = 0 OR ([RejectReason] IS NOT NULL AND LEN([RejectReason]) > 0)");
            });
        });

        // ---------- 盤點（PR 2-11） ----------
        modelBuilder.Entity<InventoryCount>(count =>
        {
            count.Property(c => c.Scope).HasConversion<string>().HasMaxLength(20);
            count.Property(c => c.Status).HasConversion<string>().HasMaxLength(20);
            count.ToTable(t =>
            {
                t.HasCheckConstraint("CK_InventoryCounts_Scope",
                    $"[Scope] IN ({string.Join(", ", Enum.GetNames<InventoryCountScope>().Select(n => $"'{n}'"))})");
                t.HasCheckConstraint("CK_InventoryCounts_Status",
                    $"[Status] IN ({string.Join(", ", Enum.GetNames<InventoryCountStatus>().Select(n => $"'{n}'"))})");
            });
            // 同一家門市同時只能有一張進行中（盤點中或待確認）的盤點：兩張同時盤同一項食材，確認時會調整兩次
            count.HasIndex(c => c.StoreId).IsUnique()
                .HasFilter($"[Status] IN ('{nameof(InventoryCountStatus.InProgress)}', '{nameof(InventoryCountStatus.Submitted)}')")
                .HasDatabaseName(UxOpenInventoryCountPerStore);
            count.HasIndex(c => new { c.StoreId, c.StartedAt });   // 盤點單列表（新的在前）
            // 盤點單是紀錄，不能因為刪除門市或帳號而消失
            count.HasOne<Store>().WithMany().HasForeignKey(c => c.StoreId).OnDelete(DeleteBehavior.Restrict);
            count.HasOne(c => c.StartedBy).WithMany().HasForeignKey(c => c.StartedByUserId).OnDelete(DeleteBehavior.Restrict);
            count.HasOne(c => c.SubmittedBy).WithMany().HasForeignKey(c => c.SubmittedByUserId).OnDelete(DeleteBehavior.Restrict);
            count.HasOne(c => c.ConfirmedBy).WithMany().HasForeignKey(c => c.ConfirmedByUserId).OnDelete(DeleteBehavior.Restrict);
            count.HasOne<AppUser>().WithMany().HasForeignKey(c => c.ReturnedByUserId).OnDelete(DeleteBehavior.Restrict);
            count.HasOne<AppUser>().WithMany().HasForeignKey(c => c.CancelledByUserId).OnDelete(DeleteBehavior.Restrict);
            count.HasMany(c => c.Lines).WithOne().HasForeignKey(l => l.InventoryCountId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PeriodExpense>(expense =>
        {
            expense.Property(e => e.Category).HasConversion<string>().HasMaxLength(30);
            // 同一家店（或總部）、同一期、同一科目只有一筆；SQL Server 的唯一索引把 NULL 視為相同，總部也只會有一筆
            expense.HasIndex(e => new { e.StoreId, e.PeriodStart, e.Category }).IsUnique();
            expense.HasOne<Store>().WithMany().HasForeignKey(e => e.StoreId).OnDelete(DeleteBehavior.Restrict);
            expense.HasOne<AppUser>().WithMany().HasForeignKey(e => e.UpdatedByUserId).OnDelete(DeleteBehavior.Restrict);
            expense.ToTable(t =>
            {
                t.HasCheckConstraint("CK_PeriodExpenses_Category",
                    $"[Category] IN ({string.Join(", ", Enum.GetNames<ExpenseCategory>().Select(n => $"'{n}'"))})");
                t.HasCheckConstraint("CK_PeriodExpenses_Amount", "[Amount] >= 0");
                // 總部費用只能記在總部，總部只能記總部費用
                t.HasCheckConstraint("CK_PeriodExpenses_Headquarters",
                    $"([StoreId] IS NULL AND [Category] = '{nameof(ExpenseCategory.HeadquartersOverhead)}') OR ([StoreId] IS NOT NULL AND [Category] <> '{nameof(ExpenseCategory.HeadquartersOverhead)}')");
            });
        });

        modelBuilder.Entity<PeriodClosing>(closing =>
        {
            closing.HasIndex(c => new { c.StoreId, c.PeriodStart }).IsUnique().HasDatabaseName(UxPeriodClosing);   // 同一家店、同一期只結算一次（同時結算由唯一索引擋下）
            closing.HasOne<Store>().WithMany().HasForeignKey(c => c.StoreId).OnDelete(DeleteBehavior.Restrict);
            closing.HasOne(c => c.ClosedBy).WithMany().HasForeignKey(c => c.ClosedByUserId).OnDelete(DeleteBehavior.Restrict);
            closing.ToTable(t => t.HasCheckConstraint("CK_PeriodClosings_Range", "[PeriodStart] <= [PeriodEnd]"));
        });

        modelBuilder.Entity<InventoryCountParticipant>(participant =>
        {
            participant.HasKey(p => new { p.InventoryCountId, p.UserId });   // 同一個人只記一次
            participant.HasOne<InventoryCount>().WithMany(c => c.Participants).HasForeignKey(p => p.InventoryCountId).OnDelete(DeleteBehavior.Cascade);
            participant.HasOne<AppUser>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<InventoryCountLine>(line =>
        {
            line.HasIndex(l => new { l.InventoryCountId, l.IngredientId }).IsUnique();   // 同一張盤點單，同一項食材只有一列
            // 用於盤點的食材不能刪除（程式先回 409，外鍵是第二道防線）：刪掉的話盤點單上會出現不存在的品項
            line.HasOne(l => l.Ingredient).WithMany().HasForeignKey(l => l.IngredientId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName(FkInventoryCountLineIngredient);
            line.HasOne<AppUser>().WithMany().HasForeignKey(l => l.CountedByUserId).OnDelete(DeleteBehavior.Restrict);
            // 數量、快照、輸入時間要一起有或一起沒有；數量不可為負。全部用 IS NULL／IS NOT NULL 明確處理 NULL（檢查清單 D8）
            line.ToTable(t => t.HasCheckConstraint("CK_InventoryCountLines_Counted",
                "([CountedQty] IS NULL AND [SystemQty] IS NULL AND [CountedAt] IS NULL) OR " +
                "([CountedQty] IS NOT NULL AND [SystemQty] IS NOT NULL AND [CountedAt] IS NOT NULL AND [CountedQty] >= 0)"));
        });

        modelBuilder.Entity<StockLog>(log =>
        {
            log.Property(l => l.Type).HasConversion<string>().HasMaxLength(20);
            var types = string.Join(", ", Enum.GetNames<StockLogType>().Select(t => $"'{t}'"));
            log.ToTable(t => t.HasCheckConstraint("CK_StockLogs_Type", $"[Type] IN ({types})"));
            log.HasOne(l => l.GoodsReceipt).WithMany().HasForeignKey(l => l.GoodsReceiptId).OnDelete(DeleteBehavior.Restrict);
            // 損耗（PR 2-10）：原因以文字存放；「損耗一定有原因、其他類型一定沒有」由 CHECK 約束保證（程式先驗證）
            log.Property(l => l.WasteReason).HasConversion<string>().HasMaxLength(20);
            var wasteReasons = string.Join(", ", Enum.GetNames<WasteReason>().Select(r => $"'{r}'"));
            // 注意 NULL：「NULL IN (...)」的結果是「未知」，CHECK 約束遇到未知會放行，所以要明確寫 IS NOT NULL
            log.ToTable(t => t.HasCheckConstraint("CK_StockLogs_WasteReason",
                $"([Type] = '{nameof(StockLogType.Waste)}' AND [WasteReason] IS NOT NULL AND [WasteReason] IN ({wasteReasons})) " +
                $"OR ([Type] <> '{nameof(StockLogType.Waste)}' AND [WasteReason] IS NULL)"));
            // 登記的人：帳號不能刪除（Restrict），紀錄才查得到是誰登記的
            log.HasOne<AppUser>().WithMany().HasForeignKey(l => l.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
            // 外鍵的索引只建在有值的列（篩選索引）：只有損耗會記錄登記者，數百萬筆出餐紀錄都是 null，
            // 一般索引會讓每一次出餐多維護一筆索引資料（PR 2-7 的原則：每個索引都要值得它的寫入成本）
            log.HasIndex(l => l.CreatedByUserId).HasFilter("[CreatedByUserId] IS NOT NULL");
            // 請求編號的唯一索引（只建在有編號的列）：同一個人重送同一個損耗請求時，同一項食材、同一個原因不會寫入兩次。
            // 包含登記者：不同的人剛好用了相同的編號時互不影響（各自的重送判斷也只看自己的紀錄）
            log.HasIndex(l => new { l.RequestId, l.CreatedByUserId, l.IngredientId, l.WasteReason }).IsUnique()
                .HasFilter("[RequestId] IS NOT NULL").HasDatabaseName(UxStockLogRequest);
            // 盤點差異連到盤點單（PR 2-11）：只有盤點類型有，其他類型一定沒有
            log.HasOne<InventoryCount>().WithMany().HasForeignKey(l => l.InventoryCountId).OnDelete(DeleteBehavior.Restrict);
            log.HasIndex(l => l.InventoryCountId).HasFilter("[InventoryCountId] IS NOT NULL");
            log.ToTable(t => t.HasCheckConstraint("CK_StockLogs_InventoryCount",
                $"([Type] = '{nameof(StockLogType.Count)}' AND [InventoryCountId] IS NOT NULL) " +
                $"OR ([Type] <> '{nameof(StockLogType.Count)}' AND [InventoryCountId] IS NULL)"));
            // 損耗列表與損耗報表依「損耗＋期間」查詢：只包含損耗的篩選索引很小，出餐寫入時也不必維護它
            // （(IngredientId, CreatedAt) 索引的 INCLUDE 沒有原因與備註，全部門市的查詢也用不到它）
            log.HasIndex(l => l.CreatedAt).HasFilter($"[Type] = '{nameof(StockLogType.Waste)}'")
                .IncludeProperties(l => new { l.IngredientId, l.Change, l.UnitCost, l.WasteReason, l.Note, l.CreatedByUserId, l.RequestId })
                .HasDatabaseName("IX_StockLogs_Waste_CreatedAt");
            // 食材消耗報表（從門市的食材找到各自的異動）與刪除食材前的檢查（這項食材有沒有出餐或進貨紀錄）都依食材查詢（PR 2-7）
            log.HasIndex(l => new { l.IngredientId, l.CreatedAt })
                .IncludeProperties(l => new { l.Change, l.Type, l.UnitCost });
        });

        modelBuilder.Entity<PurchaseOrderLine>(line =>
        {
            // 叫貨單用到的食材不可刪除（程式會先檢查並回 409，外鍵是第二道防線）
            line.HasOne(l => l.Ingredient).WithMany().HasForeignKey(l => l.IngredientId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName(FkPurchaseOrderLineIngredient);

            // 同一張叫貨單裡，同一種食材只能出現一次
            line.HasIndex(l => new { l.PurchaseOrderId, l.IngredientId }).IsUnique()
                .HasDatabaseName(UxPurchaseOrderLineIngredient)
                .IncludeProperties(l => l.UnitCost);   // 報表計算進貨金額要用叫貨單價（PR 2-7），放進索引就不必回到資料表

            // 數量的資料庫防線：叫貨量必須大於 0，已收數量不可為負
            line.ToTable(t =>
            {
                t.HasCheckConstraint("CK_PurchaseOrderLines_OrderedQty", "[OrderedQty] > 0");
                t.HasCheckConstraint("CK_PurchaseOrderLines_ReceivedQty", "[ReceivedQty] >= 0");
            });
        });

        // 配方仍在使用的食材不可刪除（預設是 CASCADE，會把配方一起刪掉，風險太高）
        modelBuilder.Entity<RecipeItem>()
            .HasOne(r => r.Ingredient)
            .WithMany()
            .HasForeignKey(r => r.IngredientId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName(FkRecipeItemIngredient);

        // 同一家門市內食材名稱不可重複；不同門市可以各有一筆「高麗菜」
        modelBuilder.Entity<Ingredient>().HasIndex(i => new { i.StoreId, i.Name }).IsUnique()
            .HasDatabaseName(UxIngredientStoreName);

        // 同一個商品的配方裡，同一種食材只能出現一次
        modelBuilder.Entity<RecipeItem>()
            .HasIndex(r => new { r.ProductId, r.IngredientId }).IsUnique()
            .HasDatabaseName(UxRecipeItemProductIngredient);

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
        // 單價：高麗菜每公斤 50 元、豬肉片每公斤 280 元、白飯每公斤 35 元、雞蛋每顆 6 元
        modelBuilder.Entity<Ingredient>().HasData(
            new Ingredient { Id = 1,   StoreId = 1, Name = "高麗菜", Unit = "g",  Stock = 5000, SafetyStock = 1000, MinOrderQty = 3000, UnitCost = 0.05m },
            new Ingredient { Id = 2,   StoreId = 1, Name = "豬肉片", Unit = "g",  Stock = 3000, SafetyStock = 800,  MinOrderQty = 2000, UnitCost = 0.28m },
            new Ingredient { Id = 3,   StoreId = 1, Name = "白飯",   Unit = "g",  Stock = 8000, SafetyStock = 2000, MinOrderQty = 5000, UnitCost = 0.035m },
            new Ingredient { Id = 101, StoreId = 2, Name = "雞蛋",   Unit = "顆", Stock = 200,  SafetyStock = 50,   MinOrderQty = 100,  UnitCost = 6m });

        // 種子商品都是總部替各門市建立的總部商品
        modelBuilder.Entity<Product>().HasData(
            new Product { Id = 1,   StoreId = 1, Name = "高麗菜炒肉飯", Price = 120, Source = ProductSource.Headquarters, IsActive = true },
            new Product { Id = 101, StoreId = 2, Name = "荷包蛋",       Price = 20,  Source = ProductSource.Headquarters, IsActive = true });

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
