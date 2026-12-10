using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using SB.Framework.Core;
using SB.Framework.Core.Attribute;
using SB.Framework.Core.Authentication;
using SB.Framework.Core.Expand;
using SB.Framework.Core.Util;
using SB.Framework.Models;
using SB.Framework.Services;

namespace SB.Framework.WebApi.Extensions;

/// <summary>
/// 用户面 token 签发：<b>所有</b> /api 登录点都必须走这里，保证 jti / TokenVersion / 会话表三者一致。
///
/// 为什么必须集中（docs/API_REDESIGN_PLAN.md §3.5）：
/// <list type="bullet">
///   <item>token 里必须带 <c>jti</c>，会话表靠它判定「是不是当前有效会话」（单点登录）；</item>
///   <item>token 里必须带 <c>TokenVersion</c>，账号级硬失效靠它生效；</item>
///   <item>登录成功必须写会话表，否则该 token 在第二个请求就会被 <c>AppSessionValidationService</c> 拒掉。</item>
/// </list>
/// 历史上 <c>ApiAuthService</c> 在「登录」和「注册」两处各拼一次 claims 并直接
/// <c>CreateToken("JwtApi", claims)</c>，没有 jti/会话 —— 这正是「新登录顶不掉旧登录」的根因。
/// </summary>
[AutoDependencyInjection]
public class AppTokenIssuer : IAppTokenIssuer
{
    private readonly IFreeSql _fsql;
    private readonly AppSessionService _sessions;
    private readonly IServiceProvider _services;
    private readonly IConfiguration _configuration;
    private readonly IHttpContextAccessor _http;
    private readonly ILogger<AppTokenIssuer> _logger;

    public AppTokenIssuer(IFreeSql fsql, AppSessionService sessions, IServiceProvider services,
        IConfiguration configuration, IHttpContextAccessor http, ILogger<AppTokenIssuer> logger)
    {
        _fsql = fsql;
        _sessions = sessions;
        _services = services;
        _configuration = configuration;
        _http = http;
        _logger = logger;
    }

    /// <summary>
    /// 为已登录用户签发 token <b>并</b>建立会话（同账号旧会话自动被顶掉）。
    /// </summary>
    /// <param name="member">登录成功的会员</param>
    /// <param name="extraClaims">附加 claim（如 Name / RoleKey）</param>
    /// <returns>accessToken 与过期时间</returns>
    public async Task<(string AccessToken, DateTime ExpiresAt)> IssueAsync(
        Member member, IEnumerable<System.Security.Claims.Claim>? extraClaims = null)
    {
        // 不能强类型注入 JwtToken：WebApi 不得反向依赖 Services。运行时按类型名解析（JwtSetup 注册为单例）
        var jwtToken = (dynamic)ResolveJwtToken();
        var minutes = ResolveExpires(_configuration);
        var expiresAt = AppTime.UtcNow.AddMinutes(minutes);
        var jti = Guid.NewGuid().ToString("N");

        // 读当前版本号（会话表与 claim 必须一致）
        var tokenVersion = await _fsql.Select<Member>()
            .Where(m => m.Id == member.Id)
            .ToOneAsync(m => m.TokenVersion);

        var http = _http.HttpContext;
        var ip = http?.Request.GetClientIP() ?? "";
        var ua = http?.Request.Headers.UserAgent.ToString() ?? "";

        var claims = new List<System.Security.Claims.Claim>
        {
            new("Id", member.Id.ToString()),
            new(System.Security.Claims.ClaimTypes.NameIdentifier, member.Id.ToString()),
            new("Username", member.Username),
            new("jti", jti),
            new("TokenVersion", tokenVersion.ToString()),
        };
        if (extraClaims != null) claims.AddRange(extraClaims);

        string token = jwtToken.CreateToken("JwtApp", claims);

        // 先签发、再落会话（落库失败则抛错，绝不发一个用不了的 token）
        await _sessions.UpsertLoginAsync(member.Id, jti, tokenVersion, expiresAt, ip, ua);

        _logger.LogInformation("用户面 token 已签发 memberId={MemberId} jti={Jti} exp={ExpiresAt:O}",
            member.Id, jti, expiresAt);

        return (token, expiresAt);
    }

    private object ResolveJwtToken()
    {
        var type = Type.GetType("SB.Framework.Core.Authentication.Jwt.JwtToken, SB.Framework.Core")
                   ?? throw new InvalidOperationException("找不到 JwtToken 类型（SB.Framework.Core 是否已加载？）");
        return _services.GetRequiredService(type);
    }

    /// <summary>读取 JwtApp:Expires（分钟），缺失时回退旧键 JwtApi:Expires，再回退 120。</summary>
    private static int ResolveExpires(IConfiguration configuration)
    {
        var raw = configuration.GetSection("JwtApp")["Expires"]
                  ?? configuration.GetSection("JwtApi")["Expires"];
        return int.TryParse(raw, out var m) && m > 0 ? m : 120;
    }
}
