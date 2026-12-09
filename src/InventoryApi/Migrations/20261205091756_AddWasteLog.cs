using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InventoryApi.Migrations
{
    /// <inheritdoc />
    public partial class AddWasteLog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_StockLogs_Type",
                table: "StockLogs");

            migrationBuilder.AddColumn<int>(
                name: "CreatedByUserId",
                table: "StockLogs",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Note",
                table: "StockLogs",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RequestId",
                table: "StockLogs",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WasteReason",
                table: "StockLogs",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockLogs_CreatedByUserId",
                table: "StockLogs",
                column: "CreatedByUserId",
                filter: "[CreatedByUserId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_StockLogs_Waste_CreatedAt",
                table: "StockLogs",
                column: "CreatedAt",
                filter: "[Type] = 'Waste'")
                .Annotation("SqlServer:Include", new[] { "IngredientId", "Change", "UnitCost", "WasteReason", "Note", "CreatedByUserId", "RequestId" });

            migrationBuilder.CreateIndex(
                name: "UX_StockLogs_RequestId",
                table: "StockLogs",
                columns: new[] { "RequestId", "CreatedByUserId", "IngredientId", "WasteReason" },
                unique: true,
                filter: "[RequestId] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockLogs_Type",
                table: "StockLogs",
                sql: "[Type] IN ('Serve', 'Receive', 'Adjust', 'Waste')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockLogs_WasteReason",
                table: "StockLogs",
                sql: "([Type] = 'Waste' AND [WasteReason] IS NOT NULL AND [WasteReason] IN ('Expired', 'Dropped', 'PrepError', 'OverPrep', 'StaffMeal', 'Comp', 'Donation')) OR ([Type] <> 'Waste' AND [WasteReason] IS NULL)");

            migrationBuilder.AddForeignKey(
                name: "FK_StockLogs_Users_CreatedByUserId",
                table: "StockLogs",
                column: "CreatedByUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 有損耗紀錄時拒絕回滾：舊版沒有損耗這個類型。刪掉紀錄會讓庫存已扣卻沒有紀錄；
            // 轉成「調整」又會讓這些食材變成可以刪除（舊版只擋出餐與進貨紀錄），刪除時連紀錄一起刪掉，歷史就查不到了。
            // 需要回滾時，請先備份並自行決定這些紀錄的處理方式
            migrationBuilder.Sql(
                "IF EXISTS (SELECT 1 FROM StockLogs WHERE Type = 'Waste') " +
                "THROW 50000, N'已有損耗紀錄，不能回滾 AddWasteLog（會失去損耗的歷史）；請先備份並處理這些紀錄', 1;");

            migrationBuilder.DropForeignKey(
                name: "FK_StockLogs_Users_CreatedByUserId",
                table: "StockLogs");

            migrationBuilder.DropIndex(
                name: "IX_StockLogs_CreatedByUserId",
                table: "StockLogs");

            migrationBuilder.DropIndex(
                name: "IX_StockLogs_Waste_CreatedAt",
                table: "StockLogs");

            migrationBuilder.DropIndex(
                name: "UX_StockLogs_RequestId",
                table: "StockLogs");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StockLogs_Type",
                table: "StockLogs");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StockLogs_WasteReason",
                table: "StockLogs");

            migrationBuilder.DropColumn(
                name: "CreatedByUserId",
                table: "StockLogs");

            migrationBuilder.DropColumn(
                name: "Note",
                table: "StockLogs");

            migrationBuilder.DropColumn(
                name: "RequestId",
                table: "StockLogs");

            migrationBuilder.DropColumn(
                name: "WasteReason",
                table: "StockLogs");

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockLogs_Type",
                table: "StockLogs",
                sql: "[Type] IN ('Serve', 'Receive', 'Adjust')");
        }
    }
}
