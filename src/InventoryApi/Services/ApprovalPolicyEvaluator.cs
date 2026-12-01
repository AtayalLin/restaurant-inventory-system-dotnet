using InventoryApi.Models;

namespace InventoryApi.Services;

/// <summary>核准判斷的結果：核准層級、套用的規則、給人看的理由（寫進叫貨單，供稽核）</summary>
public record ApprovalDecision(ApprovalLevel Level, int? PolicyId, string Reason);

/// <summary>
/// 核准規則的判斷邏輯（設計文件 3.2）。純函式、不需要資料庫，可以直接做單元測試。
/// </summary>
/// <remarks>
/// 呼叫端（PurchaseOrderService）負責從資料庫取出規則、計算金額與本週累計，這裡只負責判斷。
/// </remarks>
public static class ApprovalPolicyEvaluator
{
    /// <summary>找出某一天有效的規則：活動規則優先，沒有活動規則才用平常規則；都沒有則回傳 null</summary>
    public static StoreApprovalPolicy? FindEffective(IEnumerable<StoreApprovalPolicy> policies, DateOnly date)
    {
        // 依固定順序挑選：同一門市的活動期間不會重疊（在門市鎖內檢查），當天最多只有一條活動規則；
        // 萬一資料出現例外（例如直接用 SQL 寫入），也一律挑開始日最早、Id 最小的一條，結果不會隨查詢順序變動
        var list = policies.OrderBy(p => p.StartDate).ThenBy(p => p.Id).ToList();
        return list.FirstOrDefault(p => p.IsActiveOn(date)) ?? list.FirstOrDefault(p => p.IsDefault);
    }

    /// <summary>
    /// 判斷叫貨單的核准層級。
    /// </summary>
    /// <param name="policy">當天有效的規則；null 代表門市沒有設定規則</param>
    /// <param name="orderAmount">這張單的精確金額（不四捨五入）</param>
    /// <param name="weeklyManagerAmount">本週其他「店長可核准」且未取消的單據金額合計（不含這張單）</param>
    /// <param name="hasZeroCostLine">是否含單價為 0（總部尚未設定單價）的食材</param>
    public static ApprovalDecision Evaluate(StoreApprovalPolicy? policy, decimal orderAmount,
        decimal weeklyManagerAmount, bool hasZeroCostLine)
    {
        // 沒有規則時一律要老闆核准：設定遺漏時應該更嚴格，不應該更寬鬆
        if (policy is null)
            return new ApprovalDecision(ApprovalLevel.Owner, null, "門市沒有設定核准規則，需要老闆核准");

        // 收集「所有」原因，而不是遇到第一個就停：老闆一次就能看到這張單為什麼需要他
        var reasons = new List<string>();
        if (hasZeroCostLine)
            reasons.Add("含總部尚未設定單價的食材，無法計算金額");
        if (orderAmount > policy.MaxOrderAmount)
            reasons.Add($"金額 {Money(orderAmount)} 元超過單張上限 {Money(policy.MaxOrderAmount)} 元");
        if (policy.MaxWeeklyAmount is decimal weeklyLimit && weeklyManagerAmount + orderAmount > weeklyLimit)
            reasons.Add($"本週店長可核准的叫貨累計 {Money(weeklyManagerAmount + orderAmount)} 元，" +
                        $"超過每週上限 {Money(weeklyLimit)} 元");

        var policyName = DescribePolicy(policy);
        return reasons.Count > 0
            ? new ApprovalDecision(ApprovalLevel.Owner, policy.Id, $"{string.Join("；", reasons)}（{policyName}）")
            : new ApprovalDecision(ApprovalLevel.Manager, policy.Id,
                $"符合{policyName}：單張上限 {Money(policy.MaxOrderAmount)} 元");
    }

    /// <summary>
    /// 規則的描述，例如「平常規則」或「活動規則「台北限定餐點」（2026/12/1～2026/12/31）」，寫進理由供稽核。
    /// 含年份：每年都辦的活動，事後才分得出套用的是哪一年的規則
    /// </summary>
    private static string DescribePolicy(StoreApprovalPolicy policy) => policy.IsDefault
        ? "平常規則"
        : $"活動規則{(policy.Name is { Length: > 0 } name ? $"「{name}」" : "")}" +
          $"（{policy.StartDate?.ToString("yyyy'/'M'/'d", Invariant)}～{policy.EndDate?.ToString("yyyy'/'M'/'d", Invariant)}）";

    /// <summary>
    /// 金額顯示：千分位，有小數才顯示，最多 6 位（數量 2 位 × 單價 4 位的精確金額）。
    /// 不四捨五入到 2 位：否則 500.000001 會顯示成 500，理由變成「金額 500 元超過上限 500 元」
    /// </summary>
    private static string Money(decimal amount) => amount.ToString("#,0.######", Invariant);

    // 理由會存進資料庫供稽核，格式不能隨伺服器語系改變（例如德文的千分位是「.」、日期分隔也是「.」）。
    // 日期格式裡的 '/' 要加引號：沒加的話，「/」代表「目前語系的日期分隔符號」
    private static readonly System.Globalization.CultureInfo Invariant = System.Globalization.CultureInfo.InvariantCulture;
}
