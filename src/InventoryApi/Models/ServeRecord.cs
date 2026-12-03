namespace InventoryApi.Models;

/// <summary>
/// 出餐紀錄：每次出餐成功寫一筆「哪家門市、哪個商品、幾份、什麼時候」。
/// </summary>
/// <remarks>
/// StockLog 記錄的是「每種食材扣了多少」，無法回答「今天賣了幾份炒飯」，所以另外記錄。
/// 用途：
/// 1. 判斷商品能不能刪除：有出餐紀錄的商品只能下架（外鍵 Restrict 是第二道防線）
/// 2. 之後的「每日出餐量」報表（PR 2-5）
/// </remarks>
public class ServeRecord
{
    public int Id { get; set; }

    public int StoreId { get; set; }      // 冗餘存一份門市：報表依門市篩選時不必再 JOIN 商品表

    public int ProductId { get; set; }

    public int Quantity { get; set; }     // 出餐份數

    // 出餐當時的售價與每份成本（PR 2-5）：與叫貨單複製單價相同的做法。
    // 之後店長調整售價、總部調整食材單價，都不會改變過去的營業額與食材成本率
    [Microsoft.EntityFrameworkCore.Precision(10, 2)]
    public decimal UnitPrice { get; set; }

    // 每份成本＝Σ（配方用量 × 食材單價）。用量有 2 位小數、單價有 4 位小數，相乘最多 6 位小數；
    // 用量與單價的上限都是 999999，單項就接近 1 兆，配方可以有好幾項，所以用 decimal(28,6)：
    // 整數部分可以到 22 位，小數 6 位完整保存，不會被截掉，也不會因為昂貴食材而超出欄位範圍
    [Microsoft.EntityFrameworkCore.Precision(28, 6)]
    public decimal UnitCost { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;   // 一律存 UTC，報表再以台灣時間切日
}
