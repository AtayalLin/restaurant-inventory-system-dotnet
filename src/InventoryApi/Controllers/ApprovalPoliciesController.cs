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
    // 版本號以 HTTP 標準的 If-Match 標頭帶入（格式規則見 ApiControllerBase.TryParseIfMatch）
    [HttpDelete("{id:int}")]
    [Authorize(Roles = Roles.Owner)]
    public async Task<IActionResult> Delete(int id, [FromHeader(Name = "If-Match")] string? ifMatch)
    {
        if (TryParseIfMatch(ifMatch, out var rowVersion) is { } invalid)
            return invalid;

        var result = await policies.DeleteAsync(id, rowVersion, User.GetUserId());
        return ToActionResult(result, _ => NoContent());
    }
}
