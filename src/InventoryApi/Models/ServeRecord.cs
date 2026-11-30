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

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;   // 一律存 UTC，報表再以台灣時間切日
}
