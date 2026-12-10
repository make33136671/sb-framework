using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SB.Framework.Core.Expand;
using SB.Framework.Models;
using SB.Framework.Services;
using SB.Framework.WebApi.Extensions;

namespace SB.Framework.WebApi.Controllers;

/// <summary>
/// 用户登录会话管理（管理面 /admin）—— docs/API_REDESIGN_PLAN.md §3.5.4。
///
/// 单点登录口径（方案①）：<b>同账号全平台只允许一个有效会话</b>，踢人粒度是「按账号」，
/// 不按设备；在线列表只展示该账号的当前会话（单条），不展示设备列表。
///
/// 接口：
/// <code>
/// GET    /admin/session/detail?memberId=1   # 查该用户当前在线会话（有/无、IP、最后活跃）
/// DELETE /admin/session/revoke?memberId=1   # 踢掉该用户当前会话（账号级下线）
/// </code>
/// </summary>
[ApiController, Authorize(Policy = AuthSchemes.JwtAdmin)]
[Route("admin/session")]
public class SessionController : ControllerBase
{
    private readonly AppSessionService _sessions;
    private readonly MemberService _members;

    public SessionController(AppSessionService sessions, MemberService members)
    {
        _sessions = sessions;
        _members = members;
    }

    /// <summary>
    /// 查询会员当前登录会话。
    /// 返回 <c>{ online, session }</c>：<c>online=false</c> 表示该账号当前不在线（无会话 / 已踢 / 已过期）。
    /// </summary>
    [HttpGet("detail")]
    public async Task<object> Detail([FromQuery] int memberId)
    {
        var member = _members.Select.Where(m => m.Id == memberId).First();
        if (member == null)
            throw ApiException.NotFound("成员不存在");

        var session = await _sessions.GetDetailAsync(memberId);
        var online = session != null && AppSessionService.IsOnline(session);

        return new
        {
            memberId,
            username = member.Username,
            online,
            session = session == null ? null : new
            {
                session.Jti,
                session.Ip,
                session.UserAgent,
                session.CreatedAt,
                session.LastSeenAt,
                session.ExpiresAt,
                session.RevokedAt,
                session.RevokeReason,
                session.RevokedBy,
                online,
            },
        };
    }

    /// <summary>
    /// 踢下线：让该账号当前会话失效（该用户所有设备下线）。
    /// 执行顺序：<b>先写 DB（RevokedAt + 清 Jti + TokenVersion++）→ 再删缓存</b>，
    /// 保证 Redis / 进程重启后不会复活。
    /// </summary>
    /// <returns>204 无响应体</returns>
    [HttpDelete("revoke")]
    public async Task<IActionResult> Revoke([FromQuery] int memberId, [FromQuery] string? reason = null)
    {
        var member = _members.Select.Where(m => m.Id == memberId).First();
        if (member == null)
            throw ApiException.NotFound("成员不存在");

        var operatorName = HttpContext.User.Username();
        var affected = await _sessions.RevokeAsync(memberId,
            string.IsNullOrWhiteSpace(reason) ? SessionRevokeReason.KickedByAdmin : reason,
            operatorName);

        if (!affected)
            throw ApiException.NotFound("该账号当前没有可下线的会话");

        return NoContent();
    }

    /// <summary>
    /// 等价写法（语义更直白）：<c>POST /admin/session/logout?memberId=1</c>。
    /// </summary>
    [HttpPost("logout")]
    public Task<IActionResult> Logout([FromQuery] int memberId)
        => Revoke(memberId, SessionRevokeReason.KickedByAdmin);
}
