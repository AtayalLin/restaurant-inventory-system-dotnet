using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InventoryApi.Migrations
{
    /// <inheritdoc />
    public partial class AddGoodsReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "GoodsReceiptId",
                table: "StockLogs",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Type",
                table: "StockLogs",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Serve");   // 【手動修改】既有的異動紀錄都是出餐產生的（PR 2-4 之前只有出餐會寫入）

            migrationBuilder.AddColumn<string>(
                name: "CloseReason",
                table: "PurchaseOrders",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ClosedAt",
                table: "PurchaseOrders",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ClosedByUserId",
                table: "PurchaseOrders",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "OverReceiptTolerancePercent",
                table: "PurchaseOrders",
                type: "decimal(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            // 【手動新增】既有叫貨單的超收容差，與新單相同的規則：取「送出當天有效的規則」的容差，沒有規則時維持 0。
            // 1. 有記錄套用規則的單（店長送出）：直接取那條規則（規則採軟刪除，已刪除的也查得到）
            migrationBuilder.Sql(
                "UPDATE o SET o.OverReceiptTolerancePercent = p.OverReceiptTolerancePercent " +
                "FROM PurchaseOrders o JOIN StoreApprovalPolicies p ON p.Id = o.AppliedPolicyId;");
            // 2. 沒有記錄套用規則的單（老闆送出時不判斷核准規則）：找送出當時（台灣日期）有效的規則，
            //    活動規則優先、再來是平常規則（與 ApprovalPolicyEvaluator.FindEffective 相同的順序）；
            //    只取送出前已建立、送出時尚未刪除的規則。限制：規則若在送出後修改過容差，這裡取到的是修改後的值
            migrationBuilder.Sql(
                "UPDATE o SET o.OverReceiptTolerancePercent = x.OverReceiptTolerancePercent " +
                "FROM PurchaseOrders o CROSS APPLY (" +
                "  SELECT TOP 1 p.OverReceiptTolerancePercent FROM StoreApprovalPolicies p " +
                "  WHERE p.StoreId = o.StoreId AND p.CreatedAt <= o.SubmittedAt " +
                "    AND (p.DeletedAt IS NULL OR p.DeletedAt > o.SubmittedAt) " +
                "    AND (p.StartDate IS NULL OR CAST(DATEADD(hour, 8, o.SubmittedAt) AS date) BETWEEN p.StartDate AND p.EndDate) " +
                "  ORDER BY CASE WHEN p.StartDate IS NULL THEN 1 ELSE 0 END, p.StartDate, p.Id) x " +
                "WHERE o.AppliedPolicyId IS NULL;");

            // 【手動新增】回填完成後移除兩個 DEFAULT 約束（與先前遷移相同做法）：
            // 保留的話，之後用 SQL 新增資料時漏填會悄悄變成「出餐」或 0%，模型與資料庫也不一致
            migrationBuilder.AlterColumn<string>(
                name: "Type",
                table: "StockLogs",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(20)",
                oldMaxLength: 20,
                oldDefaultValue: "Serve");

            migrationBuilder.AlterColumn<decimal>(
                name: "OverReceiptTolerancePercent",
                table: "PurchaseOrders",
                type: "decimal(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "decimal(5,2)",
                oldPrecision: 5,
                oldScale: 2,
                oldDefaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "GoodsReceipts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PurchaseOrderId = table.Column<int>(type: "int", nullable: false),
                    StoreId = table.Column<int>(type: "int", nullable: false),
                    ReceivedByUserId = table.Column<int>(type: "int", nullable: false),
                    ReceivedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Note = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ReceivedByOrderer = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GoodsReceipts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GoodsReceipts_PurchaseOrders_PurchaseOrderId",
                        column: x => x.PurchaseOrderId,
                        principalTable: "PurchaseOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GoodsReceipts_Stores_StoreId",
                        column: x => x.StoreId,
                        principalTable: "Stores",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GoodsReceipts_Users_ReceivedByUserId",
                        column: x => x.ReceivedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "GoodsReceiptLines",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    GoodsReceiptId = table.Column<int>(type: "int", nullable: false),
                    IngredientId = table.Column<int>(type: "int", nullable: false),
                    AcceptedQty = table.Column<decimal>(type: "decimal(10,2)", precision: 10, scale: 2, nullable: false),
                    RejectedQty = table.Column<decimal>(type: "decimal(10,2)", precision: 10, scale: 2, nullable: false),
                    RejectReason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GoodsReceiptLines", x => x.Id);
                    table.CheckConstraint("CK_GoodsReceiptLines_Qty", "[AcceptedQty] >= 0 AND [RejectedQty] >= 0 AND [AcceptedQty] + [RejectedQty] > 0");
                    table.CheckConstraint("CK_GoodsReceiptLines_RejectReason", "[RejectedQty] = 0 OR ([RejectReason] IS NOT NULL AND LEN([RejectReason]) > 0)");
                    table.ForeignKey(
                        name: "FK_GoodsReceiptLines_GoodsReceipts_GoodsReceiptId",
                        column: x => x.GoodsReceiptId,
                        principalTable: "GoodsReceipts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_GoodsReceiptLines_Ingredients_IngredientId",
                        column: x => x.IngredientId,
                        principalTable: "Ingredients",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StockLogs_GoodsReceiptId",
                table: "StockLogs",
                column: "GoodsReceiptId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockLogs_Type",
                table: "StockLogs",
                sql: "[Type] IN ('Serve', 'Receive')");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseOrders_ClosedByUserId",
                table: "PurchaseOrders",
                column: "ClosedByUserId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseOrders_Tolerance",
                table: "PurchaseOrders",
                sql: "[OverReceiptTolerancePercent] BETWEEN 0 AND 100");

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceiptLines_GoodsReceiptId",
                table: "GoodsReceiptLines",
                column: "GoodsReceiptId");

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceiptLines_IngredientId",
                table: "GoodsReceiptLines",
                column: "IngredientId");

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceipts_PurchaseOrderId_ReceivedAt",
                table: "GoodsReceipts",
                columns: new[] { "PurchaseOrderId", "ReceivedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceipts_ReceivedByUserId",
                table: "GoodsReceipts",
                column: "ReceivedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_GoodsReceipts_StoreId",
                table: "GoodsReceipts",
                column: "StoreId");

            migrationBuilder.AddForeignKey(
                name: "FK_PurchaseOrders_Users_ClosedByUserId",
                table: "PurchaseOrders",
                column: "ClosedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_StockLogs_GoodsReceipts_GoodsReceiptId",
                table: "StockLogs",
                column: "GoodsReceiptId",
                principalTable: "GoodsReceipts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PurchaseOrders_Users_ClosedByUserId",
                table: "PurchaseOrders");

            migrationBuilder.DropForeignKey(
                name: "FK_StockLogs_GoodsReceipts_GoodsReceiptId",
                table: "StockLogs");

            migrationBuilder.DropTable(
                name: "GoodsReceiptLines");

            migrationBuilder.DropTable(
                name: "GoodsReceipts");

            migrationBuilder.DropIndex(
                name: "IX_StockLogs_GoodsReceiptId",
                table: "StockLogs");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StockLogs_Type",
                table: "StockLogs");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseOrders_ClosedByUserId",
                table: "PurchaseOrders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseOrders_Tolerance",
                table: "PurchaseOrders");

            migrationBuilder.DropColumn(
                name: "GoodsReceiptId",
                table: "StockLogs");

            migrationBuilder.DropColumn(
                name: "Type",
                table: "StockLogs");

            migrationBuilder.DropColumn(
                name: "CloseReason",
                table: "PurchaseOrders");

            migrationBuilder.DropColumn(
                name: "ClosedAt",
                table: "PurchaseOrders");

            migrationBuilder.DropColumn(
                name: "ClosedByUserId",
                table: "PurchaseOrders");

            migrationBuilder.DropColumn(
                name: "OverReceiptTolerancePercent",
                table: "PurchaseOrders");
        }
    }
}
