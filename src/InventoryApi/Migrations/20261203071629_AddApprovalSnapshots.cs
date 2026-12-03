using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InventoryApi.Migrations
{
    /// <inheritdoc />
    public partial class AddApprovalSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ApprovalMaxOrderAmount",
                table: "PurchaseOrders",
                type: "decimal(12,2)",
                precision: 12,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ApprovedByRole",
                table: "PurchaseOrders",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseOrders_ApprovedByRole",
                table: "PurchaseOrders",
                sql: "[ApprovedByRole] IS NULL OR [ApprovedByRole] IN ('Owner', 'Manager')");

            // 【手動新增】既有叫貨單的回填（當時的值沒有留下來，以下是可以取得的最接近的值，限制寫在 PR 2-5b 說明）：
            // 1. 核准者的角色：
            //    - 老闆層級的單只有老闆核准得了（老闆直接建的單也是），一定是 Owner，不受核准者之後升降職影響
            //    - 店長層級的單：用核准者「目前」的角色；目前已不是老闆或店長的（例如被調成員工）無法判斷，維持 null
            //      （直接複製會違反上面的 CHECK 約束，遷移失敗）
            migrationBuilder.Sql(
                "UPDATE PurchaseOrders SET ApprovedByRole = 'Owner' " +
                "WHERE ApprovedByUserId IS NOT NULL AND ApprovalLevel = 'Owner';");
            migrationBuilder.Sql(
                "UPDATE o SET o.ApprovedByRole = u.Role FROM PurchaseOrders o JOIN Users u ON u.Id = o.ApprovedByUserId " +
                "WHERE o.ApprovalLevel = 'Manager' AND u.Role IN ('Owner', 'Manager');");
            // 2. 單張上限：送出時套用的規則「目前」的上限（規則可能在送出後被修改過）；沒有套用規則的維持 null
            migrationBuilder.Sql(
                "UPDATE o SET o.ApprovalMaxOrderAmount = p.MaxOrderAmount FROM PurchaseOrders o " +
                "JOIN StoreApprovalPolicies p ON p.Id = o.AppliedPolicyId;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseOrders_ApprovedByRole",
                table: "PurchaseOrders");

            migrationBuilder.DropColumn(
                name: "ApprovalMaxOrderAmount",
                table: "PurchaseOrders");

            migrationBuilder.DropColumn(
                name: "ApprovedByRole",
                table: "PurchaseOrders");
        }
    }
}
