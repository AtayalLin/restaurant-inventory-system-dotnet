using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InventoryApi.Migrations
{
    /// <inheritdoc />
    public partial class AddReportIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ServeRecords_StoreId",
                table: "ServeRecords");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseOrderLines_PurchaseOrderId_IngredientId",
                table: "PurchaseOrderLines");

            migrationBuilder.DropIndex(
                name: "IX_GoodsReceipts_StoreId",
                table: "GoodsReceipts");

            migrationBuilder.DropIndex(
                name: "IX_GoodsReceiptLines_GoodsReceiptId",
                table: "GoodsReceiptLines");

            migrationBuilder.CreateIndex(
                name: "IX_StockLogs_IngredientId_CreatedAt",
                table: "StockLogs",
                columns: new[] { "IngredientId", "CreatedAt" })
                .Annotation("SqlServer:Include", new[] { "Change", "Type", "UnitCost" });

            migrationBuilder.CreateIndex(
                name: "IX_ServeRecords_CreatedAt",
                table: "ServeRecords",
                column: "CreatedAt")
                .Annotation("SqlServer:Include", new[] { "StoreId", "ProductId", "Quantity", "UnitPrice", "UnitCost" });

            migrationBuilder.CreateIndex(
                name: "IX_ServeRecords_StoreId_CreatedAt",
                table: "ServeRecords",
                columns: new[] { "StoreId", "CreatedAt" })
                .Annotation("SqlServer:Include", new[] { "ProductId", "Quantity", "UnitPrice", "UnitCost" });

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseOrderLines_PurchaseOrderId_IngredientId",
                table: "PurchaseOrderLines",
                columns: new[] { "PurchaseOrderId", "IngredientId" },
                unique: true)
                .Annotation("SqlServer:Include", new[] { "UnitCost" });

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceipts_StoreId_ReceivedAt",
                table: "GoodsReceipts",
                columns: new[] { "StoreId", "ReceivedAt" })
                .Annotation("SqlServer:Include", new[] { "PurchaseOrderId" });

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceiptLines_GoodsReceiptId",
                table: "GoodsReceiptLines",
                column: "GoodsReceiptId")
                .Annotation("SqlServer:Include", new[] { "IngredientId", "AcceptedQty", "RejectedQty" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_StockLogs_IngredientId_CreatedAt",
                table: "StockLogs");

            migrationBuilder.DropIndex(
                name: "IX_ServeRecords_CreatedAt",
                table: "ServeRecords");

            migrationBuilder.DropIndex(
                name: "IX_ServeRecords_StoreId_CreatedAt",
                table: "ServeRecords");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseOrderLines_PurchaseOrderId_IngredientId",
                table: "PurchaseOrderLines");

            migrationBuilder.DropIndex(
                name: "IX_GoodsReceipts_StoreId_ReceivedAt",
                table: "GoodsReceipts");

            migrationBuilder.DropIndex(
                name: "IX_GoodsReceiptLines_GoodsReceiptId",
                table: "GoodsReceiptLines");

            migrationBuilder.CreateIndex(
                name: "IX_ServeRecords_StoreId",
                table: "ServeRecords",
                column: "StoreId");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseOrderLines_PurchaseOrderId_IngredientId",
                table: "PurchaseOrderLines",
                columns: new[] { "PurchaseOrderId", "IngredientId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceipts_StoreId",
                table: "GoodsReceipts",
                column: "StoreId");

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceiptLines_GoodsReceiptId",
                table: "GoodsReceiptLines",
                column: "GoodsReceiptId");
        }
    }
}
