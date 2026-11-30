using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace InventoryApi.Migrations
{
    /// <inheritdoc />
    public partial class AddStoresAndUsers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Ingredients_Name",
                table: "Ingredients");

            // 手動調整：既有的食材與商品預設歸屬「高雄總店」（StoreId = 1）。
            // EF 產生的預設值是 0，但門市 0 不存在，後面建立外鍵時會失敗。
            // 門市 1 會在下方 InsertData 建立，且在 AddForeignKey 之前，所以外鍵檢查能通過。

            migrationBuilder.AddColumn<int>(
                name: "StoreId",
                table: "Products",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "StoreId",
                table: "Ingredients",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateTable(
                name: "Stores",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Stores", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Users",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Username = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    PasswordHash = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Role = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    StoreId = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Users", x => x.Id);
                    table.CheckConstraint("CK_Users_Role", "[Role] IN ('Owner', 'Manager', 'Staff')");
                    table.CheckConstraint("CK_Users_StoreRequiredUnlessOwner", "[Role] = 'Owner' OR [StoreId] IS NOT NULL");
                    table.ForeignKey(
                        name: "FK_Users_Stores_StoreId",
                        column: x => x.StoreId,
                        principalTable: "Stores",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.UpdateData(
                table: "Ingredients",
                keyColumn: "Id",
                keyValue: 1,
                column: "StoreId",
                value: 1);

            migrationBuilder.UpdateData(
                table: "Ingredients",
                keyColumn: "Id",
                keyValue: 2,
                column: "StoreId",
                value: 1);

            migrationBuilder.UpdateData(
                table: "Ingredients",
                keyColumn: "Id",
                keyValue: 3,
                column: "StoreId",
                value: 1);

            migrationBuilder.UpdateData(
                table: "Products",
                keyColumn: "Id",
                keyValue: 1,
                column: "StoreId",
                value: 1);

            migrationBuilder.InsertData(
                table: "Stores",
                columns: new[] { "Id", "Name" },
                values: new object[,]
                {
                    { 1, "高雄總店" },
                    { 2, "左營店" }
                });

            migrationBuilder.InsertData(
                table: "Users",
                columns: new[] { "Id", "PasswordHash", "Role", "StoreId", "Username" },
                values: new object[] { 1, "AQAAAAIAAYagAAAAEOUO7TmVeTIYtr8nizPbEUoC7R3gdOCbRWPFDo7UWWFPsgfPfU/bOwJ0oTGfDUOB6A==", "Owner", null, "boss" });

            migrationBuilder.InsertData(
                table: "Ingredients",
                columns: new[] { "Id", "MinOrderQty", "Name", "SafetyStock", "Stock", "StoreId", "Unit" },
                values: new object[] { 101, 100m, "雞蛋", 50m, 200m, 2, "顆" });

            migrationBuilder.InsertData(
                table: "Products",
                columns: new[] { "Id", "Name", "Price", "StoreId" },
                values: new object[] { 101, "荷包蛋", 20m, 2 });

            migrationBuilder.InsertData(
                table: "Users",
                columns: new[] { "Id", "PasswordHash", "Role", "StoreId", "Username" },
                values: new object[,]
                {
                    { 2, "AQAAAAIAAYagAAAAEAmAktzpeFdv+NYER8AYGIvgNrAYv+jsQUKPOYAeqeWXWtK+kMjoLgj0PPvYeT+XDQ==", "Manager", 1, "manager1" },
                    { 3, "AQAAAAIAAYagAAAAEBlALaW5bQ8FbnCHt7ZXlKcthxZTIA6ShYHyhYAMDbAc1Soy/FuoUL806FQFJSN1ag==", "Staff", 1, "staff1" },
                    { 4, "AQAAAAIAAYagAAAAEGQYVxFOQD9mFcm0vHsoFMRF7HqbpYEVJLmd7QqXuvKKnmnl6sVaUZSuLZkOdx6iGw==", "Manager", 2, "manager2" }
                });

            migrationBuilder.InsertData(
                table: "RecipeItems",
                columns: new[] { "Id", "IngredientId", "ProductId", "Quantity" },
                values: new object[] { 101, 101, 101, 1m });

            migrationBuilder.CreateIndex(
                name: "IX_Products_StoreId",
                table: "Products",
                column: "StoreId");

            migrationBuilder.CreateIndex(
                name: "IX_Ingredients_StoreId_Name",
                table: "Ingredients",
                columns: new[] { "StoreId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Users_StoreId",
                table: "Users",
                column: "StoreId");

            migrationBuilder.CreateIndex(
                name: "IX_Users_Username",
                table: "Users",
                column: "Username",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Ingredients_Stores_StoreId",
                table: "Ingredients",
                column: "StoreId",
                principalTable: "Stores",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Products_Stores_StoreId",
                table: "Products",
                column: "StoreId",
                principalTable: "Stores",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Ingredients_Stores_StoreId",
                table: "Ingredients");

            migrationBuilder.DropForeignKey(
                name: "FK_Products_Stores_StoreId",
                table: "Products");

            migrationBuilder.DropTable(
                name: "Users");

            migrationBuilder.DropTable(
                name: "Stores");

            migrationBuilder.DropIndex(
                name: "IX_Products_StoreId",
                table: "Products");

            migrationBuilder.DropIndex(
                name: "IX_Ingredients_StoreId_Name",
                table: "Ingredients");

            migrationBuilder.DeleteData(
                table: "RecipeItems",
                keyColumn: "Id",
                keyValue: 101);

            migrationBuilder.DeleteData(
                table: "Ingredients",
                keyColumn: "Id",
                keyValue: 101);

            migrationBuilder.DeleteData(
                table: "Products",
                keyColumn: "Id",
                keyValue: 101);

            migrationBuilder.DropColumn(
                name: "StoreId",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "StoreId",
                table: "Ingredients");

            migrationBuilder.CreateIndex(
                name: "IX_Ingredients_Name",
                table: "Ingredients",
                column: "Name",
                unique: true);
        }
    }
}
