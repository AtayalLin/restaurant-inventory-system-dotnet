using InventoryApi.Auth;
using InventoryApi.Dtos;
using InventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace InventoryApi.Controllers;

/// <summary>
/// 營運報表 API：/api/reports（PR 2-5、2-5b，設計文件 3.8）。
/// 營運報表（快報、商品排行、食材消耗）含營業額與成本，限老闆與店長；
/// 低庫存清單只有數量，員工也看得到（業界做法：員工只看營運資訊，完整銷售與成本報表限經理以上）。
/// 店長、員工只看得到自己門市；老闆可以用 storeId 指定門市，不指定＝全部門市的合計。
/// </summary>
[ApiController]
[Route("api/reports")]
[Authorize]
public class ReportsController(ReportService reports) : ControllerBase
{
    // GET /api/reports/daily-summary?from=2026-12-01&to=2026-12-07&storeId=
    [HttpGet("daily-summary")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public Task<IActionResult> DailySummary([FromQuery] ReportPeriodQuery query) =>
        RunAsync(query, async storeId => Ok(await reports.DailySummaryAsync(storeId, query.From!.Value, query.To!.Value)));

    // GET /api/reports/product-sales?from=&to=&storeId=
    [HttpGet("product-sales")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public Task<IActionResult> ProductSales([FromQuery] ReportPeriodQuery query) =>
        RunAsync(query, async storeId => Ok(await reports.ProductSalesAsync(storeId, query.From!.Value, query.To!.Value)));

    // GET /api/reports/consumption?from=&to=&storeId=
    [HttpGet("consumption")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public Task<IActionResult> Consumption([FromQuery] ReportPeriodQuery query) =>
        RunAsync(query, async storeId => Ok(await reports.ConsumptionAsync(storeId, query.From!.Value, query.To!.Value)));

    // GET /api/reports/waste?from=&to=&storeId=：損耗報表（PR 2-10），有金額，限老闆與店長
    [HttpGet("waste")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public Task<IActionResult> Waste([FromQuery] ReportPeriodQuery query) =>
        RunAsync(query, async storeId => Ok(await reports.WasteAsync(storeId, query.From!.Value, query.To!.Value)));

    // GET /api/reports/low-stock?storeId=：所有角色（員工也看得到）。
    // 角色限制寫在各個方法上，而不是類別上：方法上的 [Authorize] 不會取代類別上的角色限制，兩者是「都要符合」
    [HttpGet("low-stock")]
    public async Task<IActionResult> LowStock([FromQuery] int? storeId)
    {
        var (store, error) = await reports.ResolveStoreAsync(User.GetStoreScope(), storeId);
        return error is not null ? Problem(statusCode: 400, title: error) : Ok(await reports.LowStockAsync(store, User.CanReviewInventoryCounts()));
    }

    // ---------- 連鎖總部報表（PR 2-5b）：都有金額，限老闆與店長（店長只看自己門市） ----------

    // GET /api/reports/store-comparison?from=&to=&storeId=
    [HttpGet("store-comparison")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public Task<IActionResult> StoreComparison([FromQuery] ReportPeriodQuery query) =>
        RunAsync(query, async storeId => Ok(await reports.StoreComparisonAsync(storeId, query.From!.Value, query.To!.Value)));

    // GET /api/reports/inventory-valuation?storeId=：目前的庫存價值，不需要期間
    [HttpGet("inventory-valuation")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public async Task<IActionResult> InventoryValuation([FromQuery] int? storeId)
    {
        var (store, error) = await reports.ResolveStoreAsync(User.GetStoreScope(), storeId);
        return error is not null ? Problem(statusCode: 400, title: error) : Ok(await reports.InventoryValuationAsync(store));
    }

    // GET /api/reports/receipt-audit?from=&to=&storeId=
    [HttpGet("receipt-audit")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public Task<IActionResult> ReceiptAudit([FromQuery] ReportPeriodQuery query) =>
        RunAsync(query, async storeId => Ok(await reports.ReceiptAuditAsync(storeId, query.From!.Value, query.To!.Value)));

    // GET /api/reports/split-order-flags?from=&to=&storeId=
    [HttpGet("split-order-flags")]
    [Authorize(Roles = Roles.OwnerOrManager)]
    public Task<IActionResult> SplitOrderFlags([FromQuery] ReportPeriodQuery query) =>
        RunAsync(query, async storeId => Ok(await reports.SplitOrderFlagsAsync(storeId, query.From!.Value, query.To!.Value)));

    /// <summary>決定門市範圍後執行報表；老闆指定的門市不存在時回 400</summary>
    private async Task<IActionResult> RunAsync(ReportPeriodQuery query, Func<int?, Task<IActionResult>> report)
    {
        var (store, error) = await reports.ResolveStoreAsync(User.GetStoreScope(), query.StoreId);
        return error is not null ? Problem(statusCode: 400, title: error) : await report(store);
    }
}
