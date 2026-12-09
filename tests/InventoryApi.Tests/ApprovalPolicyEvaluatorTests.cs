using InventoryApi.Models;
using InventoryApi.Services;

namespace InventoryApi.Tests;

/// <summary>
/// 核准規則判斷與台灣時間計算的單元測試（PR 2-3）。純邏輯、不需要資料庫。
/// 規則見設計文件 3.2：核准只看金額；超出單張上限、超出每週累計上限、含單價 0 的食材、沒有規則，都要老闆核准。
/// </summary>
public class ApprovalPolicyEvaluatorTests
{
    private static readonly DateOnly Today = new(2026, 12, 15);

    private static StoreApprovalPolicy Default(decimal maxOrder = 5000, decimal? maxWeekly = null) =>
        new() { Id = 1, MaxOrderAmount = maxOrder, MaxWeeklyAmount = maxWeekly };

    private static StoreApprovalPolicy Campaign(DateOnly start, DateOnly end, decimal maxOrder = 12000) =>
        new() { Id = 2, Name = "台北限定餐點", MaxOrderAmount = maxOrder, StartDate = start, EndDate = end };

    // ==================== 找出有效的規則 ====================

    [Fact]
    public void 活動期間內_活動規則優先於平常規則()
    {
        var campaign = Campaign(new(2026, 12, 1), new(2026, 12, 31));

        var effective = ApprovalPolicyEvaluator.FindEffective([Default(), campaign], Today);

        Assert.Same(campaign, effective);
    }

    [Theory]
    [InlineData(2026, 12, 1)]    // 活動第一天
    [InlineData(2026, 12, 31)]   // 活動最後一天
    public void 活動的第一天與最後一天都有效(int y, int m, int d)
    {
        var campaign = Campaign(new(2026, 12, 1), new(2026, 12, 31));

        Assert.Same(campaign, ApprovalPolicyEvaluator.FindEffective([Default(), campaign], new DateOnly(y, m, d)));
    }

    [Fact]
    public void 活動結束後_自動回到平常規則_不需要排程()
    {
        var normal = Default();
        var campaign = Campaign(new(2026, 12, 1), new(2026, 12, 31));

        Assert.Same(normal, ApprovalPolicyEvaluator.FindEffective([normal, campaign], new DateOnly(2027, 1, 1)));
    }

    [Fact]
    public void 只有活動規則且不在期間內_視為沒有規則()
    {
        var campaign = Campaign(new(2026, 12, 1), new(2026, 12, 31));

        Assert.Null(ApprovalPolicyEvaluator.FindEffective([campaign], new DateOnly(2027, 1, 1)));
    }

    // ==================== 判斷核准層級 ====================

    [Fact]
    public void 門市沒有規則_一律需要老闆核准()
    {
        var decision = ApprovalPolicyEvaluator.Evaluate(null, orderAmount: 100, weeklyManagerAmount: 0, hasZeroCostLine: false);

        Assert.Equal(ApprovalLevel.Owner, decision.Level);
        Assert.Null(decision.PolicyId);
        Assert.Contains("沒有", decision.Reason);
    }

    [Theory]
    [InlineData(4999.99)]
    [InlineData(5000)]       // 剛好等於上限：仍在規則內
    public void 金額在單張上限以內_店長可以自行核准(double amount)
    {
        var decision = ApprovalPolicyEvaluator.Evaluate(Default(), (decimal)amount, 0, false);

        Assert.Equal(ApprovalLevel.Manager, decision.Level);
        Assert.Equal(1, decision.PolicyId);
    }

    [Fact]
    public void 金額超過單張上限_需要老闆核准_並說明超過多少()
    {
        // 用精確金額判斷：5000.01 只超過 0.01 元，四捨五入成整數的話會誤判為沒超過
        var decision = ApprovalPolicyEvaluator.Evaluate(Default(), 5000.01m, 0, false);

        Assert.Equal(ApprovalLevel.Owner, decision.Level);
        Assert.Equal(1, decision.PolicyId);   // 仍記錄套用的是哪一條規則，供稽核
        Assert.Contains("5,000.01", decision.Reason);
        Assert.Contains("5,000", decision.Reason);
    }

    [Fact]
    public void 拆單_本週累計加上這張單超過每週上限_需要老闆核准()
    {
        // 每張 5,000 元都在單張上限內，但本週已經有 10,000 元，再加這張就超過每週 12,000 元
        var decision = ApprovalPolicyEvaluator.Evaluate(Default(maxOrder: 5000, maxWeekly: 12000), 5000, 10000, false);

        Assert.Equal(ApprovalLevel.Owner, decision.Level);
        Assert.Contains("每週", decision.Reason);
    }

    [Fact]
    public void 本週累計加上這張單剛好等於每週上限_店長可以自行核准()
    {
        var decision = ApprovalPolicyEvaluator.Evaluate(Default(maxOrder: 5000, maxWeekly: 15000), 5000, 10000, false);

        Assert.Equal(ApprovalLevel.Manager, decision.Level);
    }

    [Fact]
    public void 沒設每週上限_只看單張上限()
    {
        var decision = ApprovalPolicyEvaluator.Evaluate(Default(maxOrder: 5000, maxWeekly: null), 5000, 999999, false);

        Assert.Equal(ApprovalLevel.Manager, decision.Level);
    }

    [Fact]
    public void 含單價為0的食材_需要老闆核准()
    {
        // 否則店長新增一個食材（單價預設 0），叫貨金額永遠是 0，可以繞過金額上限
        var decision = ApprovalPolicyEvaluator.Evaluate(Default(), 0, 0, hasZeroCostLine: true);

        Assert.Equal(ApprovalLevel.Owner, decision.Level);
        Assert.Contains("單價", decision.Reason);
    }

    [Fact]
    public void 同時違反多條_列出所有原因()
    {
        var decision = ApprovalPolicyEvaluator.Evaluate(Default(maxOrder: 5000, maxWeekly: 8000), 6000, 5000, hasZeroCostLine: true);

        Assert.Equal(ApprovalLevel.Owner, decision.Level);
        Assert.Contains("單價", decision.Reason);
        Assert.Contains("上限", decision.Reason);
        Assert.Contains("每週", decision.Reason);
    }

    [Fact]
    public void 符合活動規則時_理由中註明活動名稱()
    {
        var campaign = Campaign(new(2026, 12, 1), new(2026, 12, 31), maxOrder: 12000);

        var decision = ApprovalPolicyEvaluator.Evaluate(campaign, 10000, 0, false);

        Assert.Equal(ApprovalLevel.Manager, decision.Level);
        Assert.Equal(2, decision.PolicyId);
        Assert.Contains("台北限定餐點", decision.Reason);
    }

    [Fact]
    public void 只超過一點點時_理由顯示精確金額_不會出現金額500超過上限500這種自相矛盾的說明()
    {
        // 數量 2 位小數 × 單價 4 位小數，金額最多 6 位小數；只顯示到 2 位會四捨五入成和上限一樣的數字
        var decision = ApprovalPolicyEvaluator.Evaluate(Default(maxOrder: 500), 500.000001m, 0, false);

        Assert.Equal(ApprovalLevel.Owner, decision.Level);
        Assert.Contains("500.000001", decision.Reason);
    }

    [Fact]
    public void 理由的金額與日期格式不受伺服器語系影響()
    {
        // 理由會存進資料庫供稽核；部署到不同語系的主機，格式也要一致
        var original = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");   // 德文：千分位是「.」，日期分隔是「.」

            var decision = ApprovalPolicyEvaluator.Evaluate(Campaign(new(2026, 12, 1), new(2026, 12, 31), maxOrder: 12000), 15000, 0, false);

            Assert.Contains("15,000", decision.Reason);
            // 含年份：每年都辦的活動（例如年末活動），事後才分得出套用的是哪一年的規則
            Assert.Contains("2026/12/1～2026/12/31", decision.Reason);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = original;
        }
    }

    // ==================== 台灣時間 ====================

    [Fact]
    public void UTC換算成台灣日期_晚上4點以後就是隔天()
    {
        // UTC 15:59 = 台灣 23:59（同一天）；UTC 16:00 = 台灣隔天 00:00
        Assert.Equal(new DateOnly(2026, 11, 30), TaipeiCalendar.ToTaipeiDate(new DateTime(2026, 11, 30, 15, 59, 0, DateTimeKind.Utc)));
        Assert.Equal(new DateOnly(2026, 12, 1), TaipeiCalendar.ToTaipeiDate(new DateTime(2026, 11, 30, 16, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public void 本週從台灣時間週一0點開始_到下週一0點()
    {
        // 2026-11-30 是週一。台灣時間 11/30 00:30（UTC 11/29 16:30）屬於「11/30 這一週」
        var (start, end) = TaipeiCalendar.WeekRangeUtc(new DateTime(2026, 11, 29, 16, 30, 0, DateTimeKind.Utc));

        Assert.Equal(new DateTime(2026, 11, 29, 16, 0, 0, DateTimeKind.Utc), start);   // 台灣 11/30（一）00:00
        Assert.Equal(new DateTime(2026, 12, 6, 16, 0, 0, DateTimeKind.Utc), end);      // 台灣 12/7（一）00:00
    }

    [Fact]
    public void 台灣時間週日深夜仍屬於上一週()
    {
        // 台灣時間 11/29（日）23:59（UTC 15:59）→ 屬於 11/23（一）開始的那一週
        var (start, _) = TaipeiCalendar.WeekRangeUtc(new DateTime(2026, 11, 29, 15, 59, 0, DateTimeKind.Utc));

        Assert.Equal(new DateTime(2026, 11, 22, 16, 0, 0, DateTimeKind.Utc), start);   // 台灣 11/23（一）00:00
    }
}
