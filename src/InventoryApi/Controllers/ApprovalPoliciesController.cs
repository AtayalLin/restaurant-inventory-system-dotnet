using InventoryApi.Auth;
using InventoryApi.Dtos;
using InventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace InventoryApi.Controllers;

/// <summary>
/// 核准規則 API：/api/approval-policies（PR 2-3）。
/// 老闆新增、修改、刪除；店長只能查看自己門市的規則（下單的人不能改自己的核准門檻）；員工看不到。
/// </summary>
[ApiController]
[Route("api/approval-policies")]
[Authorize(Roles = Roles.OwnerOrManager)]
public class ApprovalPoliciesController(ApprovalPolicyService policies) : ApiControllerBase
{
    // GET /api/approval-policies：老闆看全部，店長看自己門市
    [HttpGet]
    public async Task<List<ApprovalPolicyResponse>> GetAll() =>
        (await policies.GetAllAsync(User.GetStoreScope())).Select(ApprovalPolicyResponse.From).ToList();

    // POST /api/approval-policies：一次套用到多家門市，回傳每家門市各自建立的規則
    [HttpPost]
    [Authorize(Roles = Roles.Owner)]
    public async Task<IActionResult> Create(ApprovalPolicyCreateRequest req)
    {
        var result = await policies.CreateAsync(req, User.GetUserId());
        return ToActionResult(result, list =>
            StatusCode(StatusCodes.Status201Created, list.Select(ApprovalPolicyResponse.From).ToList()));
    }

    // PUT /api/approval-policies/1：修改（需帶 rowVersion）
    [HttpPut("{id:int}")]
    [Authorize(Roles = Roles.Owner)]
    public async Task<IActionResult> Update(int id, ApprovalPolicyUpdateRequest req)
    {
        var result = await policies.UpdateAsync(id, req, User.GetUserId());
        return ToActionResult(result, p => Ok(ApprovalPolicyResponse.From(p)));
    }

    // DELETE /api/approval-policies/1（軟刪除：資料保留供稽核，清單與判斷都不再使用）
    // 版本號以 HTTP 標準的 If-Match 標頭帶入：DELETE 通常不帶 body，這是 RFC 9110 定義的條件式請求做法
    [HttpDelete("{id:int}")]
    [Authorize(Roles = Roles.Owner)]
    public async Task<IActionResult> Delete(int id, [FromHeader(Name = "If-Match")] string? ifMatch)
    {
        // 沒帶版本號：428 Precondition Required（RFC 6585），告訴前端「這個操作必須帶條件」
        if (string.IsNullOrWhiteSpace(ifMatch))
            return Problem(statusCode: 428, title: "刪除時必須以 If-Match 標頭提供 rowVersion");

        // 只接受「單一強 ETag」（例如 "AAAAAAAAB9E="）：
        // - 弱 ETag（W/"..."）依 RFC 9110 不能用在 If-Match 的比對上，永遠不會相符
        // - 「*」代表「任何版本都可以」，等於不比對版本，違背要求帶版本號的目的
        // - 多個 ETag（逗號分隔）代表「其中一個相符即可」，刪除時不需要這種彈性
        const string strongEtagOnly = "If-Match 標頭只接受單一強 ETag，例如 \"AAAAAAAAB9E=\"（rowVersion 加上雙引號）";
        var etag = ifMatch.Trim();
        if (etag.StartsWith("W/", StringComparison.Ordinal) || etag == "*" || etag.Contains(','))
            return Problem(statusCode: 400, title: strongEtagOnly);

        byte[] rowVersion;
        try
        {
            rowVersion = Convert.FromBase64String(etag.Trim('"'));   // ETag 的格式是加上雙引號的字串
        }
        catch (FormatException)
        {
            return Problem(statusCode: 400, title: strongEtagOnly);
        }

        var result = await policies.DeleteAsync(id, rowVersion, User.GetUserId());
        return ToActionResult(result, _ => NoContent());
    }
}
