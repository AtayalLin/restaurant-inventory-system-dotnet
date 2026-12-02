using System.ComponentModel.DataAnnotations;
using InventoryApi.Models;

namespace InventoryApi.Dtos;

/// <summary>新增／修改食材時前端送來的資料；只接收允許修改的欄位</summary>
public class IngredientRequest
{
    [Required(ErrorMessage = "請輸入食材名稱"), MaxLength(100)]
    public string Name { get; set; } = "";

    [Required(ErrorMessage = "請輸入單位"), MaxLength(20)]
    public string Unit { get; set; } = "";

    // 庫存相關欄位對應資料庫 decimal(10,2)：超過 2 位小數時回 400，避免被資料庫悄悄四捨五入
    [Range(typeof(decimal), "0", "99999999", ErrorMessage = "庫存不可為負數")]
    [DecimalPlaces(2)]
    public decimal Stock { get; set; }

    [Range(typeof(decimal), "0", "99999999", ErrorMessage = "安全庫存不可為負數")]
    [DecimalPlaces(2)]
    public decimal SafetyStock { get; set; }

    // 最大庫存量（PR 2-3b）：0＝未設定。可為 null：新增時未提供＝0；修改時未提供＝保留原值。
    // 這是後來才加的欄位，舊的前端修改食材時不會送，若當成 0 寫入，店長設好的最大庫存量會被悄悄清掉
    [Range(typeof(decimal), "0", "99999999", ErrorMessage = "最大庫存量不可為負數")]
    [DecimalPlaces(2)]
    public decimal? MaxStockQty { get; set; }

    // 可為 null（與單價相同）：新增時未提供＝0；修改時未提供＝保留原值。
    // 最低訂購量是總部規則，若「沒帶」被當成 0 寫入，強制規則會悄悄失效
    [Range(typeof(decimal), "0", "99999999", ErrorMessage = "最低訂購量不可為負數")]
    [DecimalPlaces(2)]
    public decimal? MinOrderQty { get; set; }

    // 單價（每 1 個單位的成本）：叫貨時計算金額用。
    // 設為可為 null：新增時未提供＝0；修改時未提供＝保留原值。
    // 單價是後來才加的欄位，舊的前端修改食材時不會送這個欄位，若當成 0 寫入，單價會被悄悄歸零
    [Range(typeof(decimal), "0", "999999", ErrorMessage = "單價不可為負數")]
    [DecimalPlaces(4)]                        // 對應資料庫 decimal(10,4)
    public decimal? UnitCost { get; set; }

    // 低於最低訂購量時是否拒絕建立叫貨單；與單價相同：新增時未提供＝false（只提醒），修改時未提供＝保留原值
    public bool? EnforceMinOrderQty { get; set; }

    // 修改時必填：前端讀取資料時拿到的版本號，送回來給樂觀鎖比對
    public byte[]? RowVersion { get; set; }

    // 只有老闆新增食材時使用（指定門市）；店長送來的值會被忽略，一律以 Token 的門市為準
    public int? StoreId { get; set; }

    /// <summary>把請求內容寫進 Entity（新增與修改共用）</summary>
    public void ApplyTo(Ingredient entity)
    {
        entity.Name = Name.Trim();
        entity.Unit = Unit.Trim();
        entity.Stock = Stock;
        entity.SafetyStock = SafetyStock;
        if (MaxStockQty is decimal maxStockQty)   // 未提供時不動原值（新增時 Entity 預設為 0＝未設定）
            entity.MaxStockQty = maxStockQty;
        if (MinOrderQty is decimal minOrderQty)   // 未提供時不動原值（新增時 Entity 預設為 0）
            entity.MinOrderQty = minOrderQty;
        if (UnitCost is decimal unitCost)   // 未提供時不動原值（新增時 Entity 預設為 0）
            entity.UnitCost = unitCost;
        if (EnforceMinOrderQty is bool enforce)
            entity.EnforceMinOrderQty = enforce;
    }
}