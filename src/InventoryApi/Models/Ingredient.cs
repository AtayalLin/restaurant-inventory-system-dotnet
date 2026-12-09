using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace InventoryApi.Models;

/// <summary>食材：出餐時依配方扣減庫存的對象</summary>
public class Ingredient
{
    public int Id { get; set; }

    public int StoreId { get; set; }          // 所屬門市；新增時由後端依登入者決定，不接受店長自行指定

    [MaxLength(100)]                          // 限制長度，才能建立唯一索引（nvarchar(max) 無法建索引）
    public string Name { get; set; } = "";

    [MaxLength(20)]
    public string Unit { get; set; } = "";    // 單位，例如 g、顆

    [Precision(10, 2)]
    public decimal Stock { get; set; }        // 目前庫存

    [Precision(10, 2)]
    public decimal SafetyStock { get; set; }  // 安全庫存，低於此值需提醒叫貨

    // 最大庫存量（PR 2-3b）：建議叫貨量＝最大庫存量 − 現有庫存 − 未到貨數量；叫貨後超過只提醒、不阻擋。
    // 0＝未設定（與最低訂購量相同的慣例）。由門市維護，不影響核准（核准只看金額，設計文件 3.2、3.6）
    [Precision(10, 2)]
    public decimal MaxStockQty { get; set; }

    [Precision(10, 2)]
    public decimal MinOrderQty { get; set; }  // 供應商最低訂購量

    // 叫貨數量低於最低訂購量時：true＝拒絕建單（400）；false＝照樣建立，只附上提醒。
    // 各供應商規定不同，因此逐項設定（業界做法：Restaurant365、HotSchedules、SAP 皆可依供應商設定）。
    // 與單價一樣屬於供應商條件，只有老闆（總部）能設定
    public bool EnforceMinOrderQty { get; set; }

    // 單價（每 1 個 Unit 的成本），叫貨時用來計算金額、判斷是否超過核准上限。
    // 精確到小數 4 位：以公克計價的食材單價很小，例如每公克 0.035 元，只到 2 位會被截成 0.04
    [Precision(10, 4)]
    public decimal UnitCost { get; set; }

    // 樂觀鎖：對應 SQL Server 的 rowversion 欄位，每次更新時由資料庫自動變更。
    // EF Core 更新時會自動加上 WHERE RowVersion = 原值；
    // 若資料已被他人修改，影響 0 筆，就會丟出 DbUpdateConcurrencyException。
    // 作用等同 Spring Boot 版的 UPDATE … WHERE version = ?
    [Timestamp]
    public byte[] RowVersion { get; set; } = null!;
}