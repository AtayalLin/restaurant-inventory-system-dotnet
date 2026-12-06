using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InventoryApi.Migrations
{
    /// <inheritdoc />
    public partial class AddInventoryCounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_StockLogs_Type",
                table: "StockLogs");

            migrationBuilder.AddColumn<decimal>(
                name: "CountVarianceApprovalPercent",
                table: "SystemSettings",
                type: "decimal(4,1)",
                precision: 4,
                scale: 1,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "RequireSeparateCountConfirmer",
                table: "SystemSettings",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "InventoryCountId",
                table: "StockLogs",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "InventoryCounts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    StoreId = table.Column<int>(type: "int", nullable: false),
                    Scope = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Note = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    StartedByUserId = table.Column<int>(type: "int", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    SubmittedByUserId = table.Column<int>(type: "int", nullable: true),
                    SubmittedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ConfirmedByUserId = table.Column<int>(type: "int", nullable: true),
                    ConfirmedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ConfirmedByCounter = table.Column<bool>(type: "bit", nullable: false),
                    OwnerApprovalRequired = table.Column<bool>(type: "bit", nullable: false),
                    ReturnedByUserId = table.Column<int>(type: "int", nullable: true),
                    ReturnedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ReturnReason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ReturnOrCancelReason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    CancelledByUserId = table.Column<int>(type: "int", nullable: true),
                    CancelledAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryCounts", x => x.Id);
                    table.CheckConstraint("CK_InventoryCounts_Scope", "[Scope] IN ('Full', 'Partial')");
                    table.CheckConstraint("CK_InventoryCounts_Status", "[Status] IN ('InProgress', 'Submitted', 'Completed', 'Cancelled')");
                    table.ForeignKey(
                        name: "FK_InventoryCounts_Stores_StoreId",
                        column: x => x.StoreId,
                        principalTable: "Stores",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryCounts_Users_CancelledByUserId",
                        column: x => x.CancelledByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryCounts_Users_ConfirmedByUserId",
                        column: x => x.ConfirmedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryCounts_Users_ReturnedByUserId",
                        column: x => x.ReturnedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryCounts_Users_StartedByUserId",
                        column: x => x.StartedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryCounts_Users_SubmittedByUserId",
                        column: x => x.SubmittedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InventoryCountParticipants",
                columns: table => new
                {
                    InventoryCountId = table.Column<int>(type: "int", nullable: false),
                    UserId = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryCountParticipants", x => new { x.InventoryCountId, x.UserId });
                    table.ForeignKey(
                        name: "FK_InventoryCountParticipants_InventoryCounts_InventoryCountId",
                        column: x => x.InventoryCountId,
                        principalTable: "InventoryCounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_InventoryCountParticipants_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryCountParticipants_UserId",
                table: "InventoryCountParticipants",
                column: "UserId");

            migrationBuilder.CreateTable(
                name: "InventoryCountLines",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    InventoryCountId = table.Column<int>(type: "int", nullable: false),
                    IngredientId = table.Column<int>(type: "int", nullable: false),
                    CountedQty = table.Column<decimal>(type: "decimal(10,2)", precision: 10, scale: 2, nullable: true),
                    SystemQty = table.Column<decimal>(type: "decimal(10,2)", precision: 10, scale: 2, nullable: true),
                    UnitCost = table.Column<decimal>(type: "decimal(10,4)", precision: 10, scale: 4, nullable: true),
                    CountedByUserId = table.Column<int>(type: "int", nullable: true),
                    CountedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    SnapshotLogId = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryCountLines", x => x.Id);
                    table.CheckConstraint("CK_InventoryCountLines_Counted", "([CountedQty] IS NULL AND [SystemQty] IS NULL AND [CountedAt] IS NULL) OR ([CountedQty] IS NOT NULL AND [SystemQty] IS NOT NULL AND [CountedAt] IS NOT NULL AND [CountedQty] >= 0)");
                    table.ForeignKey(
                        name: "FK_InventoryCountLines_Ingredients_IngredientId",
                        column: x => x.IngredientId,
                        principalTable: "Ingredients",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryCountLines_InventoryCounts_InventoryCountId",
                        column: x => x.InventoryCountId,
                        principalTable: "InventoryCounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_InventoryCountLines_Users_CountedByUserId",
                        column: x => x.CountedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.UpdateData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "CountVarianceApprovalPercent", "RequireSeparateCountConfirmer" },
                values: new object[] { 0m, false });

            // 回填既有資料：已經是大型連鎖的設定，套用連鎖的盤點建議值（要求盤點與確認分開、差異超過 2% 要老闆確認），
            // 和 RestaurantPresets 一致，customizations 才不會把它們列成「已自訂」；單店、中型維持 false／0
            migrationBuilder.Sql("UPDATE SystemSettings SET RequireSeparateCountConfirmer = 1, CountVarianceApprovalPercent = 2.0 WHERE Scale = 'Chain'");

            // 回填完移除 DEFAULT 約束（檢查清單 D1）：之後新增資料一定要明確給值
            migrationBuilder.AlterColumn<decimal>(
                name: "CountVarianceApprovalPercent",
                table: "SystemSettings",
                type: "decimal(4,1)",
                precision: 4,
                scale: 1,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "decimal(4,1)",
                oldPrecision: 4,
                oldScale: 1,
                oldDefaultValue: 0m);

            migrationBuilder.AlterColumn<bool>(
                name: "RequireSeparateCountConfirmer",
                table: "SystemSettings",
                type: "bit",
                nullable: false,
                oldClrType: typeof(bool),
                oldType: "bit",
                oldDefaultValue: false);

            migrationBuilder.AddCheckConstraint(
                name: "CK_SystemSettings_CountVariance",
                table: "SystemSettings",
                sql: "[CountVarianceApprovalPercent] BETWEEN 0 AND 100");

            migrationBuilder.CreateIndex(
                name: "IX_StockLogs_InventoryCountId",
                table: "StockLogs",
                column: "InventoryCountId",
                filter: "[InventoryCountId] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockLogs_InventoryCount",
                table: "StockLogs",
                sql: "([Type] = 'Count' AND [InventoryCountId] IS NOT NULL) OR ([Type] <> 'Count' AND [InventoryCountId] IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockLogs_Type",
                table: "StockLogs",
                sql: "[Type] IN ('Serve', 'Receive', 'Adjust', 'Waste', 'Count')");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryCountLines_CountedByUserId",
                table: "InventoryCountLines",
                column: "CountedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryCountLines_IngredientId",
                table: "InventoryCountLines",
                column: "IngredientId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryCountLines_InventoryCountId_IngredientId",
                table: "InventoryCountLines",
                columns: new[] { "InventoryCountId", "IngredientId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryCounts_CancelledByUserId",
                table: "InventoryCounts",
                column: "CancelledByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryCounts_ConfirmedByUserId",
                table: "InventoryCounts",
                column: "ConfirmedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryCounts_StartedByUserId",
                table: "InventoryCounts",
                column: "StartedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryCounts_StoreId_StartedAt",
                table: "InventoryCounts",
                columns: new[] { "StoreId", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryCounts_SubmittedByUserId",
                table: "InventoryCounts",
                column: "SubmittedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryCounts_ReturnedByUserId",
                table: "InventoryCounts",
                column: "ReturnedByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_InventoryCounts_StoreId_Open",
                table: "InventoryCounts",
                column: "StoreId",
                unique: true,
                filter: "[Status] IN ('InProgress', 'Submitted')");

            migrationBuilder.AddForeignKey(
                name: "FK_StockLogs_InventoryCounts_InventoryCountId",
                table: "StockLogs",
                column: "InventoryCountId",
                principalTable: "InventoryCounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 有盤點單或盤點差異的紀錄時拒絕回滾（與 AddWasteLog 相同的理由）：刪掉盤點差異會讓庫存已調整卻沒有紀錄，
            // 盤點單本身也是稽核紀錄。需要回滾時，請先備份並自行決定這些資料的處理方式
            migrationBuilder.Sql(
                "IF EXISTS (SELECT 1 FROM StockLogs WHERE Type = 'Count') OR EXISTS (SELECT 1 FROM InventoryCounts) " +
                "THROW 50000, N'已有盤點資料，不能回滾 AddInventoryCounts（會失去盤點的紀錄）；請先備份並處理這些資料', 1;");

            migrationBuilder.DropForeignKey(
                name: "FK_StockLogs_InventoryCounts_InventoryCountId",
                table: "StockLogs");

            migrationBuilder.DropTable(
                name: "InventoryCountParticipants");

            migrationBuilder.DropTable(
                name: "InventoryCountLines");

            migrationBuilder.DropTable(
                name: "InventoryCounts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SystemSettings_CountVariance",
                table: "SystemSettings");

            migrationBuilder.DropIndex(
                name: "IX_StockLogs_InventoryCountId",
                table: "StockLogs");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StockLogs_InventoryCount",
                table: "StockLogs");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StockLogs_Type",
                table: "StockLogs");

            migrationBuilder.DropColumn(
                name: "CountVarianceApprovalPercent",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "RequireSeparateCountConfirmer",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "InventoryCountId",
                table: "StockLogs");

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockLogs_Type",
                table: "StockLogs",
                sql: "[Type] IN ('Serve', 'Receive', 'Adjust', 'Waste')");
        }
    }
}
