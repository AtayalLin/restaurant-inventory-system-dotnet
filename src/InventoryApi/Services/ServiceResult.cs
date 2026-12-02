namespace InventoryApi.Services;

/// <summary>業務操作的結果狀態；Controller 依此轉換成 HTTP 狀態碼（見 ApiControllerBase.ToActionResult）</summary>
public enum ResultStatus
{
    Success,
    NotFound,    // 404：不存在，或屬於其他門市（不透露他店有哪些資料）
    Forbidden,   // 403：看得到，但沒有權限做這個操作（例如店長修改總部商品的配方）
    Invalid,     // 400：輸入不符規則（例如用了他店食材）
    Conflict,    // 409：與目前資料衝突（名稱重複、狀態不允許、版本號過期）
    Unprocessable, // 422：請求格式正確，但違反業務規則（例如收貨超過容差，PR 2-4）
    Busy,        // 503：同一家門市正在處理相同的操作，等太久沒結束（見 StoreLock），請稍後再試
}

/// <summary>
/// 業務操作的結果：成功時附上資料，失敗時附上給使用者看的原因。
/// Service 不直接回傳 HTTP 狀態碼，可以不透過 HTTP 單獨測試；商品、叫貨單等各個 Service 共用
/// </summary>
public record ServiceResult<T>(ResultStatus Status, T? Value = null, string? Error = null) where T : class
{
    public static ServiceResult<T> Ok(T value) => new(ResultStatus.Success, value);
    public static ServiceResult<T> Fail(ResultStatus status, string? error = null) => new(status, null, error);
}
