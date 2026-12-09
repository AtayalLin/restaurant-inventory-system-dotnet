using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InventoryApi.Migrations
{
    /// <inheritdoc />
    public partial class AddPeriodExpenses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PeriodExpenses",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    StoreId = table.Column<int>(type: "int", nullable: true),
                    PeriodStart = table.Column<DateOnly>(type: "date", nullable: false),
                    Category = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(12,2)", precision: 12, scale: 2, nullable: false),
                    UpdatedByUserId = table.Column<int>(type: "int", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PeriodExpenses", x => x.Id);
                    table.CheckConstraint("CK_PeriodExpenses_Amount", "[Amount] >= 0");
                    table.CheckConstraint("CK_PeriodExpenses_Category", "[Category] IN ('Salaries', 'Benefits', 'Utilities', 'Marketing', 'Repairs', 'Administrative', 'OtherControllable', 'Rent', 'PropertyTaxInsurance', 'Depreciation', 'Interest', 'HeadquartersOverhead')");
                    table.CheckConstraint("CK_PeriodExpenses_Headquarters", "([StoreId] IS NULL AND [Category] = 'HeadquartersOverhead') OR ([StoreId] IS NOT NULL AND [Category] <> 'HeadquartersOverhead')");
                    table.ForeignKey(
                        name: "FK_PeriodExpenses_Stores_StoreId",
                        column: x => x.StoreId,
                        principalTable: "Stores",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PeriodExpenses_Users_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PeriodExpenses_StoreId_PeriodStart_Category",
                table: "PeriodExpenses",
                columns: new[] { "StoreId", "PeriodStart", "Category" },
                unique: true,
                filter: "[StoreId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PeriodExpenses_UpdatedByUserId",
                table: "PeriodExpenses",
                column: "UpdatedByUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 已輸入的人事與費用是損益表的來源，回滾會失去它們
            migrationBuilder.Sql("IF EXISTS (SELECT 1 FROM PeriodExpenses) THROW 50000, N'已有費用資料，不能回滾 AddPeriodExpenses；請先備份並處理這些資料', 1;");

            migrationBuilder.DropTable(
                name: "PeriodExpenses");
        }
    }
}
