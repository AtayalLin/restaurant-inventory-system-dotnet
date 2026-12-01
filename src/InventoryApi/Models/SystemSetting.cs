namespace InventoryApi.Models;

/// <summary>
/// 系統設定（設計文件 3.7）：讓不同規模的餐廳用同一套程式，靠設定切換流程。只有一筆（Id = 1），只有老闆能修改。
/// </summary>
/// <remarks>
/// 之後需要依規模切換的規則都加在這裡（例如是否要求收貨與建單由不同人負責）。
/// 每個設定的預設值，都以「單店的小餐廳不用改任何設定就能使用」為原則。
/// </remarks>
public class SystemSetting
{
    public const int SingletonId = 1;

    public int Id { get; set; }

    // 老闆可以建叫貨單（預設開啟）：單店小餐廳的老闆通常就是叫貨的人；
    // 老闆建的單直接視為已核准。大型連鎖關閉後，總部只定規則與核准，不參與日常採購
    public bool OwnerCanCreatePurchaseOrders { get; set; } = true;

    public int? UpdatedByUserId { get; set; }
    public DateTime? UpdatedAt { get; set; }
}
