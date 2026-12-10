using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using SB.Framework.Core.Attribute;
using SB.Framework.Core.Authentication;
using SB.Framework.Core.Expand;
using SB.Framework.Core.Util;
using SB.Framework.Models;

namespace SB.Framework.Services;

/// <summary>
/// <see cref="AppSessionValidator"/> 的业务实现（docs/API_REDESIGN_PLAN.md §3.5.6）。
///
/// 每个 JwtApp 请求在 <c>OnTokenValidated</c> 里走一遍：
/// <code>
/// var memberId = claims.FindFirstValue("Id");
/// var current  = sessionStore.Get(memberId);           // ICacheService，miss 则查 DB 回填
///
/// if (current == null || current.RevokedAt != null)    // 无会话 / 已踢
///     fail("登录已失效，请重新登录");
/// if (current.Jti != tokenJti)                         // 别的设备登录过 → 顶掉
///     fail("账号已在其他设备登录");
/// if (current.TokenVersion != claimVersion)            // 账号级硬失效
///     fail("登录已失效，请重新登录");
///
/// sessionStore.TouchLastSeen(memberId);                // 节流更新，60s 一次
/// </code>
/// </summary>
[AutoDependencyInjection]
public class AppSessionValidationService : IAppSessionValidator
{
    private readonly AppSessionService _sessions;
    private readonly IFreeSql _fsql;
    private readonly ILogger<AppSessionValidationService> _logger;

    public AppSessionValidationService(AppSessionService sessions, IFreeSql fsql,
        ILogger<AppSessionValidationService> logger)
    {
        _sessions = sessions;
        _fsql = fsql;
        _logger = logger;
    }

    public async Task<(bool Ok, string? Reason)> ValidateAsync(HttpContext http, ClaimsPrincipal principal)
    {
        var idStr = principal.FindFirstValue("Id") ?? principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(idStr, out var memberId) || memberId <= 0)
            return (false, "登录凭证异常，请重新登录");

        var snapshot = await _sessions.GetAsync(memberId);
        if (snapshot == null)
            return (false, "登录已失效，请重新登录");

        if (snapshot.RevokedAt != null)
            return (false, "登录已被管理员下线，请重新登录");

        if (snapshot.ExpiresAt <= AppTime.UtcNow)
            return (false, "登录已过期，请重新登录");

        var jti = principal.FindFirstValue("jti") ?? principal.FindFirstValue("Jti");
        if (string.IsNullOrEmpty(jti) || !string.Equals(jti, snapshot.Jti, StringComparison.Ordinal))
            return (false, "账号已在其他设备登录，请重新登录");

        // 账号级硬失效兜底（会话表被误清也不会让旧 token 复活）
        var versionStr = principal.FindFirstValue("TokenVersion");
        if (int.TryParse(versionStr, out var claimVersion) && claimVersion != snapshot.TokenVersion)
            return (false, "登录已失效，请重新登录");

        // 账号状态：被封禁立即失效
        var status = await _fsql.Select<Member>().Where(m => m.Id == memberId).ToOneAsync(m => m.Status);
        if (status == UserStatus.Banned)
            return (false, "账号已被禁用，请重新登录");

        // 节流更新活跃时间（60s 一次），用于「在线」判定
        try { await _sessions.TouchAsync(memberId); }
        catch (Exception ex) { _logger.LogDebug(ex, "更新会话活跃时间失败 memberId={MemberId}", memberId); }

        return (true, null);
    }
}

/// <summary>
/// 用户面登录/登出的会话编排：签发 token 时写入 jti / TokenVersion，并落会话表。
/// 供 <c>ApiAuthService</c> 的登录、登出、改密码调用。
/// </summary>
[AutoDependencyInjection]
public class AppLoginService
{
    private readonly AppSessionService _sessions;
    private readonly IFreeSql _fsql;

    public AppLoginService(AppSessionService sessions, IFreeSql fsql)
    {
        _sessions = sessions;
        _fsql = fsql;
    }

    /// <summary>
    /// 登录成功后建立会话。返回需要追加到 claims 的 (jti, TokenVersion)。
    /// </summary>
    public async Task<(string Jti, int TokenVersion)> OnLoginAsync(HttpContext http, int memberId, DateTime expiresAt)
    {
        var jti = Guid.NewGuid().ToString("N");
        var tokenVersion = await _fsql.Select<Member>().Where(m => m.Id == memberId).ToOneAsync(m => m.TokenVersion);

        var ip = http.Request.GetClientIP();
        var ua = http.Request.Headers.UserAgent.ToString();

        await _sessions.UpsertLoginAsync(memberId, jti, tokenVersion, expiresAt, ip, ua);
        return (jti, tokenVersion);
    }

    /// <summary>主动退出：吊销当前会话</summary>
    public Task LogoutAsync(int memberId)
        => _sessions.RevokeAsync(memberId, SessionRevokeReason.Logout);

    /// <summary>改密码 / 封号等安全变更：强制所有旧 token 失效</summary>
    public Task ForceOfflineAsync(int memberId, string? operatorName = null)
        => _sessions.RevokeAsync(memberId, SessionRevokeReason.SecurityChange, operatorName);
}
