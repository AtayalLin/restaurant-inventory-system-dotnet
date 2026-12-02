using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Models;

/// <summary>庫存異動紀錄：每次扣庫存或進貨都寫一筆，方便追查</summary>
public class StockLog
{
    public int Id { get; set; }

    public int IngredientId { get; set; }

    [Precision(10, 2)]
    public decimal Change { get; set; }       // 正數＝入庫，負數＝扣庫存

    [MaxLength(200)]
    public string Reason { get; set; } = "";  // 異動原因，例如「出餐：高麗菜炒肉飯 x2」

    // 異動類型（PR 2-4）：報表可以分開統計「出餐用掉多少」「進貨多少」，不必解析 Reason 文字
    public StockLogType Type { get; set; } = StockLogType.Serve;

    // 進貨時連到收貨單，追查「這筆庫存是哪一次到貨的」；出餐時為 null
    public int? GoodsReceiptId { get; set; }
    public GoodsReceipt? GoodsReceipt { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;  // 一律存 UTC，顯示時再轉台灣時間
}

/// <summary>庫存異動的類型</summary>
public enum StockLogType
{
    Serve,     // 出餐扣庫存
    Receive,   // 收貨入庫
}
