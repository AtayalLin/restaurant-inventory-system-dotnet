using InventoryApi.Services;
using Microsoft.AspNetCore.Mvc;

namespace InventoryApi.Controllers;

/// <summary>Controller 共用的基底類別：把 Service 的結果統一轉成 HTTP 回應</summary>
public abstract class ApiControllerBase : ControllerBase
{
    /// <summary>成功時交給 <paramref name="onSuccess"/> 決定回應內容；失敗時一律回傳 ProblemDetails 格式</summary>
    protected IActionResult ToActionResult<T>(ServiceResult<T> result, Func<T, IActionResult> onSuccess) where T : class =>
        result.Status switch
        {
            ResultStatus.Success => onSuccess(result.Value!),
            ResultStatus.NotFound => NotFound(),
            // 用 Problem(403) 而不是 Forbid()：Forbid() 會交給認證機制處理，無法附上原因說明
            ResultStatus.Forbidden => Problem(statusCode: 403, title: result.Error),
            ResultStatus.Invalid => Problem(statusCode: 400, title: result.Error),
            ResultStatus.Conflict => Problem(statusCode: 409, title: result.Error),
            ResultStatus.Unprocessable => Problem(statusCode: 422, title: result.Error),
            ResultStatus.Busy => Problem(statusCode: 503, title: result.Error),
            _ => throw new InvalidOperationException($"未處理的狀態：{result.Status}"),
        };

    /// <summary>同上，但成功時的回應需要再查詢資料（例如附上額外的提醒）</summary>
    protected async Task<IActionResult> ToActionResultAsync<T>(ServiceResult<T> result, Func<T, Task<IActionResult>> onSuccess)
        where T : class =>
        result.Status == ResultStatus.Success
            ? await onSuccess(result.Value!)
            : ToActionResult(result, _ => throw new System.Diagnostics.UnreachableException());

    /// <summary>
    /// 從 If-Match 標頭取出版本號（刪除時使用）。格式不符時回傳錯誤回應，呼叫端直接 return 它；成功時回傳 null。
    /// </summary>
    /// <remarks>
    /// DELETE 通常不帶 body，版本號以 HTTP 標準的 If-Match 標頭帶入（RFC 9110 的條件式請求）。
    /// 只接受「單一強 ETag」（例如 "AAAAAAAAB9E="，即 rowVersion 加上雙引號）：
    /// - 弱 ETag（W/"..."）依 RFC 9110 不能用在 If-Match 的比對上，永遠不會相符
    /// - 「*」代表「任何版本都可以」，等於不比對版本，違背要求帶版本號的目的
    /// - 多個 ETag（逗號分隔）代表「其中一個相符即可」，刪除時不需要這種彈性
    /// </remarks>
    protected IActionResult? TryParseIfMatch(string? ifMatch, out byte[] rowVersion)
    {
        rowVersion = [];
        // 沒帶版本號：428 Precondition Required（RFC 6585），告訴前端「這個操作必須帶條件」
        if (string.IsNullOrWhiteSpace(ifMatch))
            return Problem(statusCode: 428, title: "刪除時必須以 If-Match 標頭提供 rowVersion");

        const string strongEtagOnly = "If-Match 標頭只接受單一強 ETag，例如 \"AAAAAAAAB9E=\"（rowVersion 加上雙引號）";
        var etag = ifMatch.Trim();
        if (etag.StartsWith("W/", StringComparison.Ordinal) || etag == "*" || etag.Contains(','))
            return Problem(statusCode: 400, title: strongEtagOnly);
        // ETag 的格式是「前後都有雙引號、中間不是空的」字串；空的 "" 會解成空的版本號，
        // 比對失敗後被誤報成 409「剛被其他人修改」，所以在這裡就當成格式錯誤
        if (etag.Length < 3 || etag[0] != '"' || etag[^1] != '"')
            return Problem(statusCode: 400, title: strongEtagOnly);

        try
        {
            rowVersion = Convert.FromBase64String(etag[1..^1]);
            return null;
        }
        catch (FormatException)
        {
            return Problem(statusCode: 400, title: strongEtagOnly);
        }
    }
}
