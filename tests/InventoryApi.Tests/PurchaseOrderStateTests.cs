using InventoryApi.Auth;
using InventoryApi.Models;
using static InventoryApi.Models.PurchaseOrderStatus;

namespace InventoryApi.Tests;

/// <summary>
/// 叫貨單狀態轉換的單元測試：只測 PurchaseOrder 類別本身的規則，不需要資料庫，執行很快。
/// 每一條「允許」與「不允許」的轉換都有對應的測試案例（狀態圖見設計文件 3.1 節）。
/// </summary>
public class PurchaseOrderStateTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc);
    private const int ManagerId = 2;
    private const int BossId = 1;

    private static PurchaseOrder OrderIn(PurchaseOrderStatus status) =>
        new() { Status = status, CreatedByUserId = ManagerId, CreatedAt = Now.AddHours(-1) };

    // ==================== 核准 ====================

    [Fact]
    public void 待核准的單可以核准_記錄核准者與時間()
    {
        var order = OrderIn(Pending);

        var error = order.Approve(BossId, Roles.Owner, Now);

        Assert.Null(error);
        Assert.Equal((Approved, BossId, Now), (order.Status, order.ApprovedByUserId, order.ApprovedAt));
        Assert.Equal(Roles.Owner, order.ApprovedByRole);   // 記下核准者當時的角色（拆單標記用，PR 2-5b）
    }

    [Theory]
    [InlineData(Approved)]
    [InlineData(PartiallyReceived)]
    [InlineData(Received)]
    [InlineData(Closed)]
    [InlineData(Cancelled)]
    public void 不是待核准的單不能核准_狀態不變(PurchaseOrderStatus status)
    {
        var order = OrderIn(status);

        var error = order.Approve(BossId, Roles.Owner, Now);

        Assert.NotNull(error);
        Assert.Equal(status, order.Status);
    }

    // ==================== 取消 ====================

    [Theory]
    [InlineData(Pending)]
    [InlineData(Approved)]
    public void 待核准與已核准的單可以取消_記錄取消者時間與原因(PurchaseOrderStatus status)
    {
        var order = OrderIn(status);

        var error = order.Cancel(ManagerId, Now, "供應商缺貨");

        Assert.Null(error);
        Assert.Equal((Cancelled, ManagerId, Now, "供應商缺貨"),
            (order.Status, order.CancelledByUserId, order.CancelledAt, order.CancelReason));
    }

    [Theory]
    [InlineData(PartiallyReceived)]   // 已有貨入庫：取消會造成帳實不符，只能結案（PR 2-4）
    [InlineData(Received)]
    [InlineData(Closed)]
    [InlineData(Cancelled)]
    public void 已開始收貨或已結束的單不能取消_狀態不變(PurchaseOrderStatus status)
    {
        var order = OrderIn(status);

        var error = order.Cancel(ManagerId, Now, null);

        Assert.NotNull(error);
        Assert.Equal(status, order.Status);
        Assert.Null(order.CancelledAt);
    }

    // ==================== 修改 ====================

    [Fact]
    public void 修改待核准的單_維持待核准並記錄修改者()
    {
        var order = OrderIn(Pending);

        var error = order.BeginRevision(ManagerId, Now);

        Assert.Null(error);
        Assert.Equal((Pending, ManagerId, Now), (order.Status, order.UpdatedByUserId, order.UpdatedAt));
        Assert.Equal(Now, order.SubmittedAt);   // 修改等於重新送出：本週累計以這個時間歸週
    }

    [Fact]
    public void 修改已核准的單_退回待核准並清除核准紀錄()
    {
        var order = OrderIn(Pending);
        order.Approve(BossId, Roles.Owner, Now.AddMinutes(-30));

        var error = order.BeginRevision(ManagerId, Now);

        // 內容變了，原本的核准不再有效（業界做法：HotSchedules、Precoro、NetSuite 皆同）
        Assert.Null(error);
        Assert.Equal(Pending, order.Status);
        Assert.Null(order.ApprovedByUserId);
        Assert.Null(order.ApprovedAt);
        Assert.Null(order.ApprovedByRole);
    }

    [Theory]
    [InlineData(PartiallyReceived)]
    [InlineData(Received)]
    [InlineData(Closed)]
    [InlineData(Cancelled)]
    public void 已開始收貨或已結束的單不能修改_狀態不變(PurchaseOrderStatus status)
    {
        var order = OrderIn(status);

        var error = order.BeginRevision(ManagerId, Now);

        Assert.NotNull(error);
        Assert.Equal(status, order.Status);
        Assert.Null(order.UpdatedAt);
    }

    // ==================== 收貨（PR 2-4） ====================

    [Theory]
    [InlineData(Approved)]
    [InlineData(PartiallyReceived)]
    public void 已核准與部分到貨的單可以收貨(PurchaseOrderStatus status)
    {
        Assert.Null(OrderIn(status).CheckCanReceive());
    }

    [Theory]
    [InlineData(Pending)]      // 還沒核准：不能讓供應商送貨
    [InlineData(Received)]     // 已經收齊
    [InlineData(Closed)]       // 結案是永久的，不會再收
    [InlineData(Cancelled)]
    public void 其他狀態的單不能收貨(PurchaseOrderStatus status)
    {
        Assert.NotNull(OrderIn(status).CheckCanReceive());
    }

    [Theory]
    [InlineData(0, 1000)]       // 容差 0%：不允許超收
    [InlineData(5, 1050)]       // 容差 5%：叫 1000 最多收 1050
    [InlineData(2.5, 1025)]
    public void 最多可收數量_等於叫貨數量乘以一加容差(decimal tolerance, decimal expected)
    {
        var order = OrderIn(Approved);
        order.OverReceiptTolerancePercent = tolerance;

        Assert.Equal(expected, order.MaxReceivableQty(new PurchaseOrderLine { OrderedQty = 1000 }));
    }

    [Fact]
    public void 部分品項收到一部分_狀態變成部分到貨()
    {
        var order = OrderWithLines(Approved, (1000, 400), (500, 0));

        order.RefreshReceiptStatus();

        Assert.Equal(PartiallyReceived, order.Status);
    }

    [Fact]
    public void 每一項都收齊_狀態變成已到齊_超收也算收齊()
    {
        var order = OrderWithLines(PartiallyReceived, (1000, 1000), (500, 520));

        order.RefreshReceiptStatus();

        Assert.Equal(Received, order.Status);
    }

    [Fact]
    public void 完全沒有收到_例如全部拒收_狀態不變()
    {
        // 拒收的量不算已收：已核准的單維持已核准，供應商補送後再收
        var order = OrderWithLines(Approved, (1000, 0));

        order.RefreshReceiptStatus();

        Assert.Equal(Approved, order.Status);
    }

    // ==================== 短收結案（PR 2-4） ====================

    [Theory]
    [InlineData(Approved)]            // 供應商確定整批都送不了
    [InlineData(PartiallyReceived)]   // 送了一部分，剩下的不會再送
    public void 已核准與部分到貨的單可以結案_記錄結案者時間與原因(PurchaseOrderStatus status)
    {
        var order = OrderIn(status);

        var error = order.Close(ManagerId, Now, "供應商缺貨，剩下的不補");

        Assert.Null(error);
        Assert.Equal((Closed, ManagerId, Now, "供應商缺貨，剩下的不補"),
            (order.Status, order.ClosedByUserId, order.ClosedAt, order.CloseReason));
    }

    [Theory]
    [InlineData(Pending)]      // 還沒核准的單應該取消，而不是結案
    [InlineData(Received)]
    [InlineData(Closed)]
    [InlineData(Cancelled)]
    public void 其他狀態的單不能結案_狀態不變(PurchaseOrderStatus status)
    {
        var order = OrderIn(status);

        var error = order.Close(ManagerId, Now, "原因");

        Assert.NotNull(error);
        Assert.Equal(status, order.Status);
        Assert.Null(order.ClosedAt);
    }

    private static PurchaseOrder OrderWithLines(PurchaseOrderStatus status, params (decimal Ordered, decimal Received)[] lines)
    {
        var order = OrderIn(status);
        order.Lines = lines.Select((l, i) => new PurchaseOrderLine { IngredientId = i + 1, OrderedQty = l.Ordered, ReceivedQty = l.Received }).ToList();
        return order;
    }
}
