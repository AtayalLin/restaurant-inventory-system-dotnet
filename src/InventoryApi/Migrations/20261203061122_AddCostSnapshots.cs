using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InventoryApi.Migrations
{
    /// <inheritdoc />
    public partial class AddCostSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_StockLogs_Type",
                table: "StockLogs");

            migrationBuilder.AddColumn<decimal>(
                name: "UnitCost",
                table: "StockLogs",
                type: "decimal(10,4)",
                precision: 10,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "UnitCost",
                table: "ServeRecords",
                type: "decimal(28,6)",
                precision: 28,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "UnitPrice",
                table: "ServeRecords",
                type: "decimal(10,2)",
                precision: 10,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockLogs_Type",
                table: "StockLogs",
                sql: "[Type] IN ('Serve', 'Receive', 'Adjust')");

            // 【手動新增】既有資料的成本快照回填。當時的值沒有留下來，以下是可以取得的最接近的值（限制寫在 PR 2-5 說明）：
            // 1. 出餐紀錄：售價＝商品目前的售價；每份成本＝Σ（配方用量 × 食材目前的單價），與新程式相同的算法
            migrationBuilder.Sql(
                "UPDATE r SET r.UnitPrice = p.Price, " +
                "  r.UnitCost = ISNULL((SELECT SUM(ri.Quantity * i.UnitCost) FROM RecipeItems ri " +
                "                       JOIN Ingredients i ON i.Id = ri.IngredientId WHERE ri.ProductId = p.Id), 0) " +
                "FROM ServeRecords r JOIN Products p ON p.Id = r.ProductId;");
            // 2. 進貨的異動紀錄：叫貨單上的單價（這是當時的真實值，收貨單 → 叫貨單 → 同一項食材的品項）
            migrationBuilder.Sql(
                "UPDATE l SET l.UnitCost = ol.UnitCost FROM StockLogs l " +
                "JOIN GoodsReceipts gr ON gr.Id = l.GoodsReceiptId " +
                "JOIN PurchaseOrderLines ol ON ol.PurchaseOrderId = gr.PurchaseOrderId AND ol.IngredientId = l.IngredientId " +
                "WHERE l.Type = 'Receive';");
            // 3. 出餐的異動紀錄：食材目前的單價（食材已刪除的紀錄維持 0）
            migrationBuilder.Sql(
                "UPDATE l SET l.UnitCost = i.UnitCost FROM StockLogs l JOIN Ingredients i ON i.Id = l.IngredientId " +
                "WHERE l.Type = 'Serve';");

            // 【手動新增】回填完成後移除 DEFAULT 約束（與先前遷移相同做法）
            migrationBuilder.AlterColumn<decimal>(
                name: "UnitCost", table: "ServeRecords", type: "decimal(28,6)", precision: 28, scale: 6, nullable: false,
                oldClrType: typeof(decimal), oldType: "decimal(28,6)", oldPrecision: 28, oldScale: 6, oldDefaultValue: 0m);
            migrationBuilder.AlterColumn<decimal>(
                name: "UnitPrice", table: "ServeRecords", type: "decimal(10,2)", precision: 10, scale: 2, nullable: false,
                oldClrType: typeof(decimal), oldType: "decimal(10,2)", oldPrecision: 10, oldScale: 2, oldDefaultValue: 0m);
            migrationBuilder.AlterColumn<decimal>(
                name: "UnitCost", table: "StockLogs", type: "decimal(10,4)", precision: 10, scale: 4, nullable: false,
                oldClrType: typeof(decimal), oldType: "decimal(10,4)", oldPrecision: 10, oldScale: 4, oldDefaultValue: 0m);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_StockLogs_Type",
                table: "StockLogs");

            migrationBuilder.DropColumn(
                name: "UnitCost",
                table: "StockLogs");

            migrationBuilder.DropColumn(
                name: "UnitCost",
                table: "ServeRecords");

            migrationBuilder.DropColumn(
                name: "UnitPrice",
                table: "ServeRecords");

            // 【手動新增】回滾前先刪除「手動調整」的異動紀錄：上一版的 CHECK 約束不允許這個類型，
            // 不刪除的話加回約束時會失敗、回滾卡在一半。回滾會遺失這些紀錄（寫在 PR 2-5 說明）
            migrationBuilder.Sql("DELETE FROM StockLogs WHERE [Type] = 'Adjust';");

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockLogs_Type",
                table: "StockLogs",
                sql: "[Type] IN ('Serve', 'Receive')");
        }
    }
}
