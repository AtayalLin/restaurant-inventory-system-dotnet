using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InventoryApi.Migrations
{
    /// <inheritdoc />
    public partial class AddApprovalPolicies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AppliedPolicyId",
                table: "PurchaseOrders",
                type: "int",
                nullable: true);

            // 【手動修改】既有叫貨單的核准層級回填為 Owner：PR 2-3 之前只有老闆能核准。
            // EF Core 自動產生的預設值是 ""，不符合下方的 CHECK 約束，建立約束時遷移會失敗
            migrationBuilder.AddColumn<string>(
                name: "ApprovalLevel",
                table: "PurchaseOrders",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Owner");

            migrationBuilder.AddColumn<string>(
                name: "ApprovalReason",
                table: "PurchaseOrders",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SubmittedAt",
                table: "PurchaseOrders",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            // 【手動新增】回填既有叫貨單：
            // - 判斷理由：稽核時看得出這些單為什麼是由老闆核准
            // - 最後送出時間：有修改過就用修改時間，否則用建單時間（AddColumn 的預設值是西元 1 年，不能留著）
            migrationBuilder.Sql(
                "UPDATE PurchaseOrders SET ApprovalReason = N'核准規則上線前建立的叫貨單，一律由老闆核准' WHERE ApprovalReason IS NULL;");
            migrationBuilder.Sql(
                "UPDATE PurchaseOrders SET SubmittedAt = COALESCE(UpdatedAt, CreatedAt);");

            // 【手動新增】回填完成後移除兩個 DEFAULT 約束（與先前遷移相同做法）：
            // 保留的話，之後用 SQL 新增叫貨單時漏填，會悄悄變成 Owner 或西元 1 年，模型與資料庫也不一致
            migrationBuilder.AlterColumn<string>(
                name: "ApprovalLevel",
                table: "PurchaseOrders",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(20)",
                oldMaxLength: 20,
                oldDefaultValue: "Owner");

            migrationBuilder.AlterColumn<DateTime>(
                name: "SubmittedAt",
                table: "PurchaseOrders",
                type: "datetime2",
                nullable: false,
                oldClrType: typeof(DateTime),
                oldType: "datetime2",
                oldDefaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.CreateTable(
                name: "StoreApprovalPolicies",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    StoreId = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    MaxOrderAmount = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: false),
                    MaxWeeklyAmount = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: true),
                    OverReceiptTolerancePercent = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false),
                    StartDate = table.Column<DateOnly>(type: "date", nullable: true),
                    EndDate = table.Column<DateOnly>(type: "date", nullable: true),
                    CreatedByUserId = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedByUserId = table.Column<int>(type: "int", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeletedByUserId = table.Column<int>(type: "int", nullable: true),
                    DeletedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoreApprovalPolicies", x => x.Id);
                    table.CheckConstraint("CK_StoreApprovalPolicies_Amounts", "[MaxOrderAmount] >= 0 AND ([MaxWeeklyAmount] IS NULL OR [MaxWeeklyAmount] >= [MaxOrderAmount])");
                    table.CheckConstraint("CK_StoreApprovalPolicies_Period", "([StartDate] IS NULL AND [EndDate] IS NULL) OR ([StartDate] IS NOT NULL AND [EndDate] IS NOT NULL AND [StartDate] <= [EndDate])");
                    table.CheckConstraint("CK_StoreApprovalPolicies_Tolerance", "[OverReceiptTolerancePercent] BETWEEN 0 AND 100");
                    table.ForeignKey(
                        name: "FK_StoreApprovalPolicies_Stores_StoreId",
                        column: x => x.StoreId,
                        principalTable: "Stores",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StoreApprovalPolicies_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StoreApprovalPolicies_Users_DeletedByUserId",
                        column: x => x.DeletedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StoreApprovalPolicies_Users_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SystemSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OwnerCanCreatePurchaseOrders = table.Column<bool>(type: "bit", nullable: false),
                    UpdatedByUserId = table.Column<int>(type: "int", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SystemSettings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SystemSettings_Users_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "SystemSettings",
                columns: new[] { "Id", "OwnerCanCreatePurchaseOrders", "UpdatedAt", "UpdatedByUserId" },
                values: new object[] { 1, true, null, null });

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseOrders_AppliedPolicyId",
                table: "PurchaseOrders",
                column: "AppliedPolicyId");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseOrders_StoreId_SubmittedAt",
                table: "PurchaseOrders",
                columns: new[] { "StoreId", "SubmittedAt" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseOrders_ApprovalLevel",
                table: "PurchaseOrders",
                sql: "[ApprovalLevel] IN ('Manager', 'Owner')");

            migrationBuilder.CreateIndex(
                name: "IX_StoreApprovalPolicies_CreatedByUserId",
                table: "StoreApprovalPolicies",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_StoreApprovalPolicies_DeletedByUserId",
                table: "StoreApprovalPolicies",
                column: "DeletedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_StoreApprovalPolicies_StoreId_Default",
                table: "StoreApprovalPolicies",
                column: "StoreId",
                unique: true,
                filter: "[StartDate] IS NULL AND [DeletedAt] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_StoreApprovalPolicies_StoreId_StartDate",
                table: "StoreApprovalPolicies",
                columns: new[] { "StoreId", "StartDate" });

            migrationBuilder.CreateIndex(
                name: "IX_StoreApprovalPolicies_UpdatedByUserId",
                table: "StoreApprovalPolicies",
                column: "UpdatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_SystemSettings_UpdatedByUserId",
                table: "SystemSettings",
                column: "UpdatedByUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_PurchaseOrders_StoreApprovalPolicies_AppliedPolicyId",
                table: "PurchaseOrders",
                column: "AppliedPolicyId",
                principalTable: "StoreApprovalPolicies",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PurchaseOrders_StoreApprovalPolicies_AppliedPolicyId",
                table: "PurchaseOrders");

            migrationBuilder.DropTable(
                name: "StoreApprovalPolicies");

            migrationBuilder.DropTable(
                name: "SystemSettings");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseOrders_AppliedPolicyId",
                table: "PurchaseOrders");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseOrders_StoreId_SubmittedAt",
                table: "PurchaseOrders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseOrders_ApprovalLevel",
                table: "PurchaseOrders");

            migrationBuilder.DropColumn(
                name: "AppliedPolicyId",
                table: "PurchaseOrders");

            migrationBuilder.DropColumn(
                name: "ApprovalLevel",
                table: "PurchaseOrders");

            migrationBuilder.DropColumn(
                name: "ApprovalReason",
                table: "PurchaseOrders");

            migrationBuilder.DropColumn(
                name: "SubmittedAt",
                table: "PurchaseOrders");
        }
    }
}
