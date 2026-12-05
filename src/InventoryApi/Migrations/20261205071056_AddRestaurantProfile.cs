using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InventoryApi.Migrations
{
    /// <inheritdoc />
    public partial class AddRestaurantProfile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BusinessType",
                table: "SystemSettings",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "FullService");

            migrationBuilder.AddColumn<DateOnly>(
                name: "PeriodAnchorDate",
                table: "SystemSettings",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReportingPeriod",
                table: "SystemSettings",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "CalendarMonth");

            migrationBuilder.AddColumn<string>(
                name: "Scale",
                table: "SystemSettings",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "SingleStore");

            migrationBuilder.AddColumn<decimal>(
                name: "TargetFoodCostPercent",
                table: "SystemSettings",
                type: "decimal(4,1)",
                precision: 4,
                scale: 1,
                nullable: false,
                defaultValue: 30m);

            migrationBuilder.AddColumn<decimal>(
                name: "TargetLaborCostPercent",
                table: "SystemSettings",
                type: "decimal(4,1)",
                precision: 4,
                scale: 1,
                nullable: false,
                defaultValue: 30m);

            migrationBuilder.UpdateData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "BusinessType", "PeriodAnchorDate", "ReportingPeriod", "Scale", "TargetFoodCostPercent", "TargetLaborCostPercent" },
                values: new object[] { "FullService", null, "CalendarMonth", "SingleStore", 30m, 30m });

            // 回填既有資料：新欄位先用預設值（單店・正餐・自然月・目標 30%／30%）填入；
            // 已經關閉「老闆可以建單」的餐廳，就是大型連鎖的設定方式（3.7 節），規模回填為 Chain，其他沿用預設
            migrationBuilder.Sql("UPDATE SystemSettings SET Scale = 'Chain' WHERE OwnerCanCreatePurchaseOrders = 0");

            // 回填完移除 DEFAULT 約束：之後新增資料一定要明確給值，漏填會被資料庫擋下，而不是悄悄變成預設值

            migrationBuilder.AlterColumn<string>(
                name: "BusinessType",
                table: "SystemSettings",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(20)",
                oldMaxLength: 20,
                oldDefaultValue: "FullService");

            migrationBuilder.AlterColumn<string>(
                name: "ReportingPeriod",
                table: "SystemSettings",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(20)",
                oldMaxLength: 20,
                oldDefaultValue: "CalendarMonth");

            migrationBuilder.AlterColumn<string>(
                name: "Scale",
                table: "SystemSettings",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(20)",
                oldMaxLength: 20,
                oldDefaultValue: "SingleStore");

            migrationBuilder.AlterColumn<decimal>(
                name: "TargetFoodCostPercent",
                table: "SystemSettings",
                type: "decimal(4,1)",
                precision: 4,
                scale: 1,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "decimal(4,1)",
                oldPrecision: 4,
                oldScale: 1,
                oldDefaultValue: 30m);

            migrationBuilder.AlterColumn<decimal>(
                name: "TargetLaborCostPercent",
                table: "SystemSettings",
                type: "decimal(4,1)",
                precision: 4,
                scale: 1,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "decimal(4,1)",
                oldPrecision: 4,
                oldScale: 1,
                oldDefaultValue: 30m);

            migrationBuilder.AddCheckConstraint(
                name: "CK_SystemSettings_BusinessType",
                table: "SystemSettings",
                sql: "[BusinessType] IN ('QuickService', 'Beverage', 'FullService', 'Buffet')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SystemSettings_PeriodAnchor",
                table: "SystemSettings",
                sql: "[ReportingPeriod] <> 'FourWeekPeriods' OR [PeriodAnchorDate] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SystemSettings_ReportingPeriod",
                table: "SystemSettings",
                sql: "[ReportingPeriod] IN ('CalendarMonth', 'FourWeekPeriods')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SystemSettings_Scale",
                table: "SystemSettings",
                sql: "[Scale] IN ('SingleStore', 'MultiStore', 'Chain')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SystemSettings_Targets",
                table: "SystemSettings",
                sql: "[TargetFoodCostPercent] BETWEEN 0 AND 100 AND [TargetLaborCostPercent] BETWEEN 0 AND 100");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SystemSettings_BusinessType",
                table: "SystemSettings");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SystemSettings_PeriodAnchor",
                table: "SystemSettings");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SystemSettings_ReportingPeriod",
                table: "SystemSettings");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SystemSettings_Scale",
                table: "SystemSettings");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SystemSettings_Targets",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "BusinessType",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "PeriodAnchorDate",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "ReportingPeriod",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "Scale",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "TargetFoodCostPercent",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "TargetLaborCostPercent",
                table: "SystemSettings");
        }
    }
}
