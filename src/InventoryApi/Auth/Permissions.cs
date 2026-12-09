namespace InventoryApi.Auth;

/// <summary>
/// 權限清單（PR 2-8）：告訴前端「目前登入的人能做什麼」，前端依此決定要顯示哪些區塊與按鈕。
/// </summary>
/// <remarks>
/// <para>
/// 為什麼不讓前端直接看角色：角色和權限分開（OWASP 的建議），前端只問「有沒有這項權限」，
/// 之後新增角色（例如區經理）或調整分工時，只要改這裡，前端不用改。
/// 與 Toast POS 的做法相同：權限依職務（角色）指派，首頁只顯示有權限的功能。
/// </para>
/// <para>
/// 權限分到「哪一類資料」：總部的食材與商品、超出規則的叫貨單各有獨立的權限，前端看回應資料（商品來源、叫貨單的核准層級）
/// 就知道某一筆適用哪一項，所以清單說可以的操作，API 一定允許。
/// 這份清單只影響「畫面上顯示什麼」，真正的權限檢查仍在每支 API（[Authorize] 與 Service 的規則）。
/// 兩者必須一致，由 PermissionTests 對每一項權限 × 每一種身分實際呼叫 API 驗證。
/// </para>
/// </remarks>
public static class Permissions
{
    public const string Serve = "serve";                                    // 出餐
    public const string IngredientsView = "ingredients.view";              // 查看食材與庫存
    public const string IngredientsManage = "ingredients.manage";          // 新增、修改、刪除食材，調整庫存與標準量
    public const string IngredientsManageHeadquarters = "ingredients.manageHeadquarters"; // 設定單價與供應商條件；修改、刪除總部管理的食材
    public const string CostsView = "costs.view";                           // 看得到金額（單價、叫貨金額、核准理由）
    public const string ProductsView = "products.view";                    // 查看商品與配方
    public const string ProductsManage = "products.manage";                // 新增、修改店限定商品，調整門市售價與上下架
    public const string ProductsManageHeadquarters = "products.manageHeadquarters"; // 建立總部商品；修改總部商品的名稱與配方、刪除總部商品
    public const string PurchaseOrdersView = "purchaseOrders.view";        // 查看叫貨單
    public const string PurchaseOrdersCreate = "purchaseOrders.create";    // 建立、修改叫貨單
    public const string PurchaseOrdersApprove = "purchaseOrders.approve";  // 核准規則內的單（每張單的 approvalLevel = Manager）
    public const string PurchaseOrdersApproveOwnerLevel = "purchaseOrders.approveOwnerLevel"; // 也能核准超出規則、需要老闆核准的單
    public const string PurchaseOrdersCancel = "purchaseOrders.cancel";    // 取消叫貨單
    public const string PurchaseOrdersClose = "purchaseOrders.close";      // 短收結案
    public const string ReceiptsCreate = "receipts.create";                // 收貨入庫
    public const string WasteLog = "waste.log";                            // 登記損耗（PR 2-10）
    public const string InventoryCountsCount = "inventoryCounts.count";    // 輸入盤點數量、送出（PR 2-11）
    public const string InventoryCountsManage = "inventoryCounts.manage";  // 開始盤點（PR 2-11）
    public const string InventoryCountsConfirm = "inventoryCounts.confirm"; // 檢視差異：確認並調整庫存、退回重盤、取消（PR 2-11）
    public const string StockLevelsManage = "stockLevels.manage";          // 庫存活動與標準量修改紀錄
    public const string ApprovalPoliciesView = "approvalPolicies.view";    // 查看核准規則
    public const string ApprovalPoliciesManage = "approvalPolicies.manage"; // 新增、修改、刪除核准規則
    public const string SettingsManage = "settings.manage";                // 修改系統設定
    public const string ReportsLowStock = "reports.lowStock";              // 低庫存清單（只有數量）
    public const string ReportsOperations = "reports.operations";          // 營運報表：每日快報、商品排行、食材消耗
    public const string ReportsChain = "reports.chain";                    // 連鎖總部報表：門市比較、庫存價值、收貨稽核、拆單標記

    /// <summary>所有權限名稱（測試用來確認每一項權限都有對應的 API 探測）</summary>
    public static readonly IReadOnlyList<string> All =
    [
        Serve, IngredientsView, IngredientsManage, IngredientsManageHeadquarters, CostsView, ProductsView, ProductsManage, ProductsManageHeadquarters,
        PurchaseOrdersView, PurchaseOrdersCreate, PurchaseOrdersApprove, PurchaseOrdersApproveOwnerLevel, PurchaseOrdersCancel, PurchaseOrdersClose,
        ReceiptsCreate, WasteLog, InventoryCountsCount, InventoryCountsManage, InventoryCountsConfirm, StockLevelsManage, ApprovalPoliciesView, ApprovalPoliciesManage, SettingsManage,
        ReportsLowStock, ReportsOperations, ReportsChain,
    ];

    /// <summary>依角色與系統設定算出權限清單</summary>
    /// <param name="ownerCanCreatePurchaseOrders">系統設定「老闆可以建單」：關閉時老闆不能建單、收貨、登記損耗、盤點（大型連鎖模式，日常作業交給門市；確認、退回、取消盤點仍可以）</param>
    public static IReadOnlyList<string> For(string role, bool ownerCanCreatePurchaseOrders) => role switch
    {
        // 老闆（總部）：全部；「建單、收貨、登記損耗、盤點」這些日常作業跟著系統設定（大型連鎖關閉後交給門市）；確認、退回、取消盤點不受限
        Roles.Owner => ownerCanCreatePurchaseOrders
            ? All
            : All.Except([PurchaseOrdersCreate, ReceiptsCreate, WasteLog, InventoryCountsCount, InventoryCountsManage]).ToList(),
        // 店長：自己門市的日常管理。不能定單價（核准金額以單價計算）、不能改總部的食材與商品（各店份量要一致）、
        // 不能核准超出規則的單、不能改核准規則與系統設定
        Roles.Manager => All.Except([IngredientsManageHeadquarters, ProductsManageHeadquarters, PurchaseOrdersApproveOwnerLevel,
            ApprovalPoliciesManage, SettingsManage]).ToList(),
        // 員工：現場作業（出餐、收貨、看該補什麼），看不到任何金額
        Roles.Staff => [Serve, IngredientsView, ProductsView, PurchaseOrdersView, ReceiptsCreate, WasteLog, InventoryCountsCount, ReportsLowStock],
        // 白名單：不認得的角色沒有任何權限（之後新增角色時要明確加在這裡）
        _ => [],
    };
}
