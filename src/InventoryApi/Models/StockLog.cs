using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Models;

/// <summary>庫存異動紀錄：每次扣庫存、進貨、調整或損耗都寫一筆，方便追查</summary>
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

    // 異動當時的單價（PR 2-5）：出餐時是食材當時的單價，進貨時是叫貨單上的單價。
    // 食材消耗報表的理論成本用這個值計算，之後總部調整單價，過去的報表不會跟著變，
    // 也和商品銷售排行（用出餐當時的每份成本）對得起來
    [Precision(10, 4)]
    public decimal UnitCost { get; set; }

    // 進貨時連到收貨單，追查「這筆庫存是哪一次到貨的」；出餐時為 null
    public int? GoodsReceiptId { get; set; }
    public GoodsReceipt? GoodsReceipt { get; set; }

    // 損耗的原因（PR 2-10）：只有損耗才有，其他類型為 null（資料庫的 CHECK 約束保證）
    public WasteReason? WasteReason { get; set; }

    // 損耗的備註（PR 2-10），例如「冷藏太久」；選填
    [MaxLength(200)]
    public string? Note { get; set; }

    // 登記的人（PR 2-10 起的損耗會記錄）；之前的紀錄沒有記錄操作者，為 null
    public int? CreatedByUserId { get; set; }

    // 前端產生的請求編號（PR 2-10）：連點兩下或網路逾時後重送同一個損耗請求時，只扣一次庫存
    public Guid? RequestId { get; set; }

    // 盤點差異連到盤點單（PR 2-11）：追查「這筆調整是哪一次盤點的結果」；其他類型為 null
    public int? InventoryCountId { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;  // 一律存 UTC，顯示時再轉台灣時間
}

/// <summary>庫存異動的類型</summary>
public enum StockLogType
{
    Serve,     // 出餐扣庫存
    Receive,   // 收貨入庫
    Adjust,    // 手動調整庫存（例如盤點短少，PR 2-5）：消耗報表才對得起帳
    Waste,     // 損耗（PR 2-10）：過期、掉落、做錯等「已知原因」的損失，和無法解釋的差異分開
    Count,     // 盤點差異（PR 2-11）：盤點數量和系統數量的差，是差異報表裡「無法解釋的差異」的來源
}

/// <summary>
/// 損耗原因（PR 2-10）：固定清單，不設「其他」。每個原因對應一個要改善的流程
/// （MarketMan、MarginEdge、Toast 的做法；Supy 也建議拿掉大雜燴的選項，否則大家都會選它）
/// </summary>
public enum WasteReason
{
    Expired,     // 過期腐壞 → 叫貨量、先進先出
    Dropped,     // 掉落污染 → 動線、容器
    PrepError,   // 做錯重做 → 教育訓練、出單
    OverPrep,    // 備料過量 → 備料量的估算
    StaffMeal,   // 員工餐 → 依店內規定
    Comp,        // 招待 → 招待規定
    Donation,    // 捐贈
}

/// <summary>損耗原因的中文名稱</summary>
public static class WasteReasons
{
    public static string Text(WasteReason reason) => reason switch
    {
        WasteReason.Expired => "過期腐壞",
        WasteReason.Dropped => "掉落污染",
        WasteReason.PrepError => "做錯重做",
        WasteReason.OverPrep => "備料過量",
        WasteReason.StaffMeal => "員工餐",
        WasteReason.Comp => "招待",
        WasteReason.Donation => "捐贈",
        _ => reason.ToString(),
    };
}
