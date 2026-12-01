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
            ResultStatus.Busy => Problem(statusCode: 503, title: result.Error),
            _ => throw new InvalidOperationException($"未處理的狀態：{result.Status}"),
        };
}
