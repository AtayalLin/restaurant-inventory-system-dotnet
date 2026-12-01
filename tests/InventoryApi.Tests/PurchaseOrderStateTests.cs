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

        var error = order.Approve(BossId, Now);

        Assert.Null(error);
        Assert.Equal((Approved, BossId, Now), (order.Status, order.ApprovedByUserId, order.ApprovedAt));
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

        var error = order.Approve(BossId, Now);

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
        order.Approve(BossId, Now.AddMinutes(-30));

        var error = order.BeginRevision(ManagerId, Now);

        // 內容變了，原本的核准不再有效（業界做法：HotSchedules、Precoro、NetSuite 皆同）
        Assert.Null(error);
        Assert.Equal(Pending, order.Status);
        Assert.Null(order.ApprovedByUserId);
        Assert.Null(order.ApprovedAt);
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
}
