using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Models;

/// <summary>
/// 收貨單（PR 2-4，設計文件 3.3）：每次到貨產生一張，一張叫貨單可以分好幾次收貨（部分到貨）。
/// </summary>
/// <remarks>
/// 收貨在同一個資料庫交易中完成：寫入收貨單、累加叫貨單的已收數量與狀態、增加食材庫存、寫入進貨的庫存異動紀錄。
/// 收貨單是驗收紀錄，不能修改或刪除；收錯了要用之後的庫存調整處理（列為後續功能）。
/// </remarks>
public class GoodsReceipt
{
    public int Id { get; set; }

    public int PurchaseOrderId { get; set; }
    public int StoreId { get; set; }                  // 冗餘存一份：依門市查詢收貨紀錄時不必再 join 叫貨單

    public int ReceivedByUserId { get; set; }
    public AppUser? ReceivedBy { get; set; }
    public DateTime ReceivedAt { get; set; }

    [MaxLength(200)]
    public string? Note { get; set; }                 // 例如「司機遲到 30 分鐘」

    // 下單與收貨是同一人：允許（小店人手不足），但標記起來供事後稽核（設計文件第 2 節的內部控制原則）。
    // 下單者＝建立或最後修改（重新送出）叫貨單的人
    public bool ReceivedByOrderer { get; set; }

    public List<GoodsReceiptLine> Lines { get; set; } = [];
}

/// <summary>
/// 收貨單的一項：實收（合格、入庫）與拒收（品質不符、不入庫）分開記錄。
/// 拒收的量不算已收，叫貨單保持開啟，供應商可以補送；不補就結案（業界做法：HotSchedules 每一項都記錄收下或拒收與原因）
/// </summary>
public class GoodsReceiptLine
{
    public int Id { get; set; }

    public int GoodsReceiptId { get; set; }

    public int IngredientId { get; set; }
    public Ingredient? Ingredient { get; set; }

    [Precision(10, 2)]
    public decimal AcceptedQty { get; set; }          // 實收：入庫、計入叫貨單的已收數量

    [Precision(10, 2)]
    public decimal RejectedQty { get; set; }          // 拒收：退回供應商，不入庫

    [MaxLength(200)]
    public string? RejectReason { get; set; }         // 有拒收時必填，之後向供應商要求折讓時有依據
}
