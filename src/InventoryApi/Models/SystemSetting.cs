namespace InventoryApi.Models;

/// <summary>
/// 系統設定（設計文件 3.7、3.9）：讓不同規模的餐廳用同一套程式，靠設定切換流程。只有一筆（Id = 1），只有老闆能修改。
/// </summary>
/// <remarks>
/// <para>
/// 老闆先選「規模」與「業態」，系統帶入預設值（<see cref="Services.RestaurantPresets"/>）；每一項仍可以個別調整。
/// 規模與業態只是「預設值從哪裡來」的標籤，真正生效的是各項設定的值。
/// </para>
/// <para>每個設定的預設值，都以「單店的小餐廳不用改任何設定就能使用」為原則。</para>
/// </remarks>
public class SystemSetting
{
    public const int SingletonId = 1;

    public int Id { get; set; }

    /// <summary>餐廳規模（PR 2-9）：決定流程類設定的預設值（例如老闆可不可以建單）</summary>
    public RestaurantScale Scale { get; set; } = RestaurantScale.SingleStore;

    /// <summary>業態（PR 2-9）：決定成本目標值的預設（不同業態的食材與人事比例差很多）</summary>
    public BusinessType BusinessType { get; set; } = BusinessType.FullService;

    // 老闆可以建叫貨單（預設開啟）：單店小餐廳的老闆通常就是叫貨的人；
    // 老闆建的單直接視為已核准。大型連鎖關閉後，總部只定規則與核准，不參與日常採購
    public bool OwnerCanCreatePurchaseOrders { get; set; } = true;

    /// <summary>報表期間（PR 2-9）：自然月，或 13 期（每期 4 週）</summary>
    public ReportingPeriodType ReportingPeriod { get; set; } = ReportingPeriodType.CalendarMonth;

    /// <summary>13 期的起始日（台灣日期）：第 1 期從這天開始，之後每 28 天一期；自然月時不使用</summary>
    public DateOnly? PeriodAnchorDate { get; set; }

    /// <summary>食材成本率目標（%，小數一位）：報表與儀表板用來標示「超過目標」</summary>
    [Microsoft.EntityFrameworkCore.Precision(4, 1)]
    public decimal TargetFoodCostPercent { get; set; } = 30m;

    /// <summary>人事成本率目標（%，小數一位）；主要成本目標＝食材＋人事，不另外存，兩者才不會對不起來</summary>
    [Microsoft.EntityFrameworkCore.Precision(4, 1)]
    public decimal TargetLaborCostPercent { get; set; } = 30m;

    /// <summary>
    /// 盤點的人不能自己確認（PR 2-11）：輸入數量或送出的人（包括老闆），不能確認同一張盤點單。
    /// 大型連鎖預設開啟（內控：盤點與核對分開，GAO）；小店人手不足預設關閉，只標記起來
    /// </summary>
    public bool RequireSeparateCountConfirmer { get; set; }

    /// <summary>
    /// 盤點差異的門檻（%，小數一位；0＝不設）（PR 2-11）：差異金額（絕對值合計）占庫存價值超過這個比例時，
    /// 要老闆確認。大型連鎖預設 2%（業界常說差異 2% 以內算控管良好）
    /// </summary>
    [Microsoft.EntityFrameworkCore.Precision(4, 1)]
    public decimal CountVarianceApprovalPercent { get; set; }

    /// <summary>
    /// 食材差異的提醒門檻（%，小數一位；0＝不設）（PR 2-12）：實際與理論食材成本的差距占營業額超過這個比例時，
    /// 差異報表標示提醒（Restaurant365 的 variance cap）。中型與大型連鎖預設 2%（業界常說 2% 以內算控管良好）
    /// </summary>
    [Microsoft.EntityFrameworkCore.Precision(4, 1)]
    public decimal FoodVarianceAlertPercent { get; set; }

    /// <summary>期末沒有全盤不能結算（PR 2-12）：大型連鎖預設開啟（每期全盤，期與期才能比較）</summary>
    public bool RequireFullCountToClose { get; set; }

    public int? UpdatedByUserId { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

/// <summary>餐廳規模</summary>
public enum RestaurantScale
{
    SingleStore,   // 單店：老闆通常兼店長，直接叫貨
    MultiStore,    // 中型：數家門市，老闆仍會參與採購
    Chain,         // 大型連鎖：總部定規則與核准，日常叫貨與收貨交給門市
}

/// <summary>業態（決定成本目標值的預設）</summary>
public enum BusinessType
{
    QuickService,  // 速食、快速休閒
    Beverage,      // 飲料店
    FullService,   // 正餐（有桌邊服務）
    Buffet,        // 吃到飽
}

/// <summary>報表期間的切法</summary>
public enum ReportingPeriodType
{
    CalendarMonth,     // 自然月：台灣的月營收、營業稅都以月為單位
    FourWeekPeriods,   // 13 期：每期 28 天、都在同一個星期幾開始，期與期才能公平比較（連鎖常用）
}
