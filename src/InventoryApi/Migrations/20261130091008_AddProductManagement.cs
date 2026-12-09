using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InventoryApi.Migrations
{
    /// <inheritdoc />
    public partial class AddProductManagement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 原本 StoreId 的單欄索引由下方的 (StoreId, Name) 唯一索引取代：
            // StoreId 是複合索引的第一欄，外鍵查詢與依門市篩選仍能使用，不需要兩個索引
            migrationBuilder.DropIndex(
                name: "IX_Products_StoreId",
                table: "Products");

            // 【手動修改】下面兩個 defaultValue 是 EF Core 自動產生後改過的，只影響「套用遷移當下已存在」的資料列：
            // - IsActive：自動產生的是 false，會讓既有商品全部變成下架、無法出餐 → 改為 true（維持原本可出餐）
            // - Source：自動產生的是 ""，不符合下方的 CHECK 約束，建立約束時遷移會失敗
            //   → 改為 Headquarters（階段 1 以前的商品都是總部建立的）
            // 之後新增的商品一律由程式明確指定這兩個值，不依賴資料庫預設值
            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "Products",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "Source",
                table: "Products",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Headquarters");

            migrationBuilder.AddColumn<decimal>(
                name: "UnitCost",
                table: "Ingredients",
                type: "decimal(10,4)",
                precision: 10,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "ServeRecords",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    StoreId = table.Column<int>(type: "int", nullable: false),
                    ProductId = table.Column<int>(type: "int", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServeRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ServeRecords_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ServeRecords_Stores_StoreId",
                        column: x => x.StoreId,
                        principalTable: "Stores",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.UpdateData(
                table: "Ingredients",
                keyColumn: "Id",
                keyValue: 1,
                column: "UnitCost",
                value: 0.05m);

            migrationBuilder.UpdateData(
                table: "Ingredients",
                keyColumn: "Id",
                keyValue: 2,
                column: "UnitCost",
                value: 0.28m);

            migrationBuilder.UpdateData(
                table: "Ingredients",
                keyColumn: "Id",
                keyValue: 3,
                column: "UnitCost",
                value: 0.035m);

            migrationBuilder.UpdateData(
                table: "Ingredients",
                keyColumn: "Id",
                keyValue: 101,
                column: "UnitCost",
                value: 6m);

            migrationBuilder.UpdateData(
                table: "Products",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "IsActive", "Source" },
                values: new object[] { true, "Headquarters" });

            migrationBuilder.UpdateData(
                table: "Products",
                keyColumn: "Id",
                keyValue: 101,
                columns: new[] { "IsActive", "Source" },
                values: new object[] { true, "Headquarters" });

            // 【手動新增】既有資料回填完成後，移除上面 AddColumn 留下的資料庫 DEFAULT 約束。
            // 這些預設值只用來回填既有資料；若保留下來，之後有人用 SQL 直接新增商品卻沒填 Source，
            // 會悄悄變成「總部商品」，繞過「只有老闆能建立總部商品」的規則。
            // 移除後，資料庫結構與 EF Core 模型一致（模型中這三個欄位都沒有預設值），漏填時會直接報錯
            migrationBuilder.AlterColumn<bool>(
                name: "IsActive",
                table: "Products",
                type: "bit",
                nullable: false,
                oldClrType: typeof(bool),
                oldType: "bit",
                oldDefaultValue: true);

            migrationBuilder.AlterColumn<string>(
                name: "Source",
                table: "Products",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(20)",
                oldMaxLength: 20,
                oldDefaultValue: "Headquarters");

            migrationBuilder.AlterColumn<decimal>(
                name: "UnitCost",
                table: "Ingredients",
                type: "decimal(10,4)",
                precision: 10,
                scale: 4,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "decimal(10,4)",
                oldPrecision: 10,
                oldScale: 4,
                oldDefaultValue: 0m);

            // 【手動新增】建立「同門市商品名稱不可重複」的唯一索引之前，先處理既有的重複名稱：
            // 階段 1 沒有這條規則，若資料庫已有同名商品，建立索引會失敗、整個遷移無法套用。
            // 做法：每組重複名稱保留 Id 最小的一筆原名，其餘在名稱後加上「 (#Id)」，不刪除任何資料。
            // 截到 85 字是為了加上後綴後仍在 100 字的欄位長度內
            migrationBuilder.Sql("""
                WITH Duplicates AS (
                    SELECT Id, ROW_NUMBER() OVER (PARTITION BY StoreId, Name ORDER BY Id) AS RowNo
                    FROM Products
                )
                UPDATE p
                SET Name = LEFT(p.Name, 85) + N' (#' + CAST(p.Id AS nvarchar(10)) + N')'
                FROM Products p
                JOIN Duplicates d ON d.Id = p.Id
                WHERE d.RowNo > 1;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Products_StoreId_Name",
                table: "Products",
                columns: new[] { "StoreId", "Name" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Products_Source",
                table: "Products",
                sql: "[Source] IN ('Headquarters', 'StoreExclusive')");

            migrationBuilder.CreateIndex(
                name: "IX_ServeRecords_ProductId",
                table: "ServeRecords",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_ServeRecords_StoreId",
                table: "ServeRecords",
                column: "StoreId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ServeRecords");

            migrationBuilder.DropIndex(
                name: "IX_Products_StoreId_Name",
                table: "Products");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Products_Source",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "IsActive",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "Source",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "UnitCost",
                table: "Ingredients");

            migrationBuilder.CreateIndex(
                name: "IX_Products_StoreId",
                table: "Products",
                column: "StoreId");
        }
    }
}
