using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InventoryApi.Migrations
{
    /// <inheritdoc />
    public partial class AddStockLevels : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "MaxStockQty",
                table: "Ingredients",
                type: "decimal(10,2)",
                precision: 10,
                scale: 2,
                nullable: false,
                defaultValue: 0m);   // 既有食材回填為 0＝未設定（不會突然出現建議叫貨量或超量提醒）

            // 【手動新增】回填完成後移除 DEFAULT 約束（與先前遷移相同做法）：
            // 保留的話，模型與資料庫不一致，之後用 SQL 新增食材時漏填也不會被發現
            migrationBuilder.AlterColumn<decimal>(
                name: "MaxStockQty",
                table: "Ingredients",
                type: "decimal(10,2)",
                precision: 10,
                scale: 2,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "decimal(10,2)",
                oldPrecision: 10,
                oldScale: 2,
                oldDefaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "StockLevelCampaigns",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    StoreId = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    StartDate = table.Column<DateOnly>(type: "date", nullable: false),
                    EndDate = table.Column<DateOnly>(type: "date", nullable: false),
                    CreatedByUserId = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedByUserId = table.Column<int>(type: "int", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StockLevelCampaigns", x => x.Id);
                    table.CheckConstraint("CK_StockLevelCampaigns_Period", "[StartDate] <= [EndDate]");
                    table.ForeignKey(
                        name: "FK_StockLevelCampaigns_Stores_StoreId",
                        column: x => x.StoreId,
                        principalTable: "Stores",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StockLevelCampaigns_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StockLevelCampaigns_Users_UpdatedByUserId",
                        column: x => x.UpdatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StockLevelCampaignItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CampaignId = table.Column<int>(type: "int", nullable: false),
                    IngredientId = table.Column<int>(type: "int", nullable: false),
                    SafetyStock = table.Column<decimal>(type: "decimal(10,2)", precision: 10, scale: 2, nullable: false),
                    MaxStockQty = table.Column<decimal>(type: "decimal(10,2)", precision: 10, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StockLevelCampaignItems", x => x.Id);
                    table.CheckConstraint("CK_StockLevelCampaignItems_Levels", "[SafetyStock] >= 0 AND [MaxStockQty] > 0 AND [MaxStockQty] >= [SafetyStock]");
                    table.ForeignKey(
                        name: "FK_StockLevelCampaignItems_Ingredients_IngredientId",
                        column: x => x.IngredientId,
                        principalTable: "Ingredients",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StockLevelCampaignItems_StockLevelCampaigns_CampaignId",
                        column: x => x.CampaignId,
                        principalTable: "StockLevelCampaigns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "StockLevelChangeLogs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    StoreId = table.Column<int>(type: "int", nullable: false),
                    IngredientId = table.Column<int>(type: "int", nullable: true),
                    IngredientName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    CampaignId = table.Column<int>(type: "int", nullable: true),
                    CampaignName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    CampaignStartDate = table.Column<DateOnly>(type: "date", nullable: true),
                    CampaignEndDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Action = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    OldSafetyStock = table.Column<decimal>(type: "decimal(10,2)", precision: 10, scale: 2, nullable: true),
                    NewSafetyStock = table.Column<decimal>(type: "decimal(10,2)", precision: 10, scale: 2, nullable: true),
                    OldMaxStockQty = table.Column<decimal>(type: "decimal(10,2)", precision: 10, scale: 2, nullable: true),
                    NewMaxStockQty = table.Column<decimal>(type: "decimal(10,2)", precision: 10, scale: 2, nullable: true),
                    ChangedByUserId = table.Column<int>(type: "int", nullable: false),
                    ChangedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StockLevelChangeLogs", x => x.Id);
                    table.CheckConstraint("CK_StockLevelChangeLogs_Action", "[Action] IN ('IngredientCreated', 'IngredientUpdated', 'CampaignCreated', 'CampaignUpdated', 'CampaignDeleted')");
                    table.ForeignKey(
                        name: "FK_StockLevelChangeLogs_Ingredients_IngredientId",
                        column: x => x.IngredientId,
                        principalTable: "Ingredients",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_StockLevelChangeLogs_StockLevelCampaigns_CampaignId",
                        column: x => x.CampaignId,
                        principalTable: "StockLevelCampaigns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_StockLevelChangeLogs_Stores_StoreId",
                        column: x => x.StoreId,
                        principalTable: "Stores",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StockLevelChangeLogs_Users_ChangedByUserId",
                        column: x => x.ChangedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.UpdateData(
                table: "Ingredients",
                keyColumn: "Id",
                keyValue: 1,
                column: "MaxStockQty",
                value: 0m);

            migrationBuilder.UpdateData(
                table: "Ingredients",
                keyColumn: "Id",
                keyValue: 2,
                column: "MaxStockQty",
                value: 0m);

            migrationBuilder.UpdateData(
                table: "Ingredients",
                keyColumn: "Id",
                keyValue: 3,
                column: "MaxStockQty",
                value: 0m);

            migrationBuilder.UpdateData(
                table: "Ingredients",
                keyColumn: "Id",
                keyValue: 101,
                column: "MaxStockQty",
                value: 0m);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Ingredients_MaxStockQty",
                table: "Ingredients",
                sql: "[MaxStockQty] = 0 OR [MaxStockQty] >= [SafetyStock]");

            migrationBuilder.CreateIndex(
                name: "IX_StockLevelCampaignItems_CampaignId_IngredientId",
                table: "StockLevelCampaignItems",
                columns: new[] { "CampaignId", "IngredientId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockLevelCampaignItems_IngredientId",
                table: "StockLevelCampaignItems",
                column: "IngredientId");

            migrationBuilder.CreateIndex(
                name: "IX_StockLevelCampaigns_CreatedByUserId",
                table: "StockLevelCampaigns",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_StockLevelCampaigns_StoreId_StartDate",
                table: "StockLevelCampaigns",
                columns: new[] { "StoreId", "StartDate" });

            migrationBuilder.CreateIndex(
                name: "IX_StockLevelCampaigns_UpdatedByUserId",
                table: "StockLevelCampaigns",
                column: "UpdatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_StockLevelChangeLogs_CampaignId",
                table: "StockLevelChangeLogs",
                column: "CampaignId");

            migrationBuilder.CreateIndex(
                name: "IX_StockLevelChangeLogs_ChangedByUserId",
                table: "StockLevelChangeLogs",
                column: "ChangedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_StockLevelChangeLogs_IngredientId_ChangedAt",
                table: "StockLevelChangeLogs",
                columns: new[] { "IngredientId", "ChangedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_StockLevelChangeLogs_StoreId_ChangedAt",
                table: "StockLevelChangeLogs",
                columns: new[] { "StoreId", "ChangedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "StockLevelCampaignItems");

            migrationBuilder.DropTable(
                name: "StockLevelChangeLogs");

            migrationBuilder.DropTable(
                name: "StockLevelCampaigns");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Ingredients_MaxStockQty",
                table: "Ingredients");

            migrationBuilder.DropColumn(
                name: "MaxStockQty",
                table: "Ingredients");
        }
    }
}
