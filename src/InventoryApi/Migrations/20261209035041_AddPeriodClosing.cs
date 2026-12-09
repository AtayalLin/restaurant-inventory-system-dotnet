using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InventoryApi.Migrations
{
    /// <inheritdoc />
    public partial class AddPeriodClosing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "FoodVarianceAlertPercent",
                table: "SystemSettings",
                type: "decimal(4,1)",
                precision: 4,
                scale: 1,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "RequireFullCountToClose",
                table: "SystemSettings",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "PeriodClosings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    StoreId = table.Column<int>(type: "int", nullable: false),
                    PeriodStart = table.Column<DateOnly>(type: "date", nullable: false),
                    PeriodEnd = table.Column<DateOnly>(type: "date", nullable: false),
                    ClosedByUserId = table.Column<int>(type: "int", nullable: false),
                    ClosedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    SnapshotJson = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PeriodClosings", x => x.Id);
                    table.CheckConstraint("CK_PeriodClosings_Range", "[PeriodStart] <= [PeriodEnd]");
                    table.ForeignKey(
                        name: "FK_PeriodClosings_Stores_StoreId",
                        column: x => x.StoreId,
                        principalTable: "Stores",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PeriodClosings_Users_ClosedByUserId",
                        column: x => x.ClosedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.UpdateData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "FoodVarianceAlertPercent", "RequireFullCountToClose" },
                values: new object[] { 0m, false });

            // 既有的設定依規模回填建議值（與 RestaurantPresets 一致）：中型、大型連鎖差異提醒 2%；大型連鎖期末要全盤才能結算
            migrationBuilder.Sql("UPDATE SystemSettings SET FoodVarianceAlertPercent = 2.0 WHERE Scale IN ('MultiStore', 'Chain')");
            migrationBuilder.Sql("UPDATE SystemSettings SET RequireFullCountToClose = 1 WHERE Scale = 'Chain'");

            // 回填完移除 DEFAULT 約束：之後新增的設定都要明確給值（核心檢查 D1）
            migrationBuilder.AlterColumn<decimal>(name: "FoodVarianceAlertPercent", table: "SystemSettings", type: "decimal(4,1)",
                precision: 4, scale: 1, nullable: false, oldClrType: typeof(decimal), oldType: "decimal(4,1)", oldPrecision: 4, oldScale: 1, oldDefaultValue: 0m);
            migrationBuilder.AlterColumn<bool>(name: "RequireFullCountToClose", table: "SystemSettings", type: "bit", nullable: false,
                oldClrType: typeof(bool), oldType: "bit", oldDefaultValue: false);

            migrationBuilder.AddCheckConstraint(
                name: "CK_SystemSettings_FoodVarianceAlert",
                table: "SystemSettings",
                sql: "[FoodVarianceAlertPercent] BETWEEN 0 AND 100");

            migrationBuilder.CreateIndex(
                name: "IX_PeriodClosings_ClosedByUserId",
                table: "PeriodClosings",
                column: "ClosedByUserId");

            migrationBuilder.CreateIndex(
                name: "UX_PeriodClosings_StoreId_PeriodStart",
                table: "PeriodClosings",
                columns: new[] { "StoreId", "PeriodStart" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 已結算的期間是給老闆看過的紀錄，回滾會失去它們
            migrationBuilder.Sql("IF EXISTS (SELECT 1 FROM PeriodClosings) THROW 50000, N'已有期間結算的紀錄，不能回滾 AddPeriodClosing；請先備份並處理這些資料', 1;");

            migrationBuilder.DropTable(
                name: "PeriodClosings");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SystemSettings_FoodVarianceAlert",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "FoodVarianceAlertPercent",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "RequireFullCountToClose",
                table: "SystemSettings");
        }
    }
}
