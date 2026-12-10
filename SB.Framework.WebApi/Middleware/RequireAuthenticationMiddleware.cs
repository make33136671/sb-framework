using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SB.Framework.Core.Expand;
using SB.Framework.Core.Util;
using SB.Framework.Models;
using SB.Framework.WebApi.Extensions;

namespace SB.Framework.WebApi.Middleware;

/// <summary>
/// 强制认证守卫（<b>授权中间件的兜底，不替代它</b>）。
///
/// 为什么需要它（实测踩坑，别删）：
/// 框架一度只靠 <c>app.MapControllers().RequireAuthorization(...)</c> + <c>UseAuthorization()</c>，
/// 端点上明明有 <c>AuthorizeAttribute[policy=JwtAdmin]</c> 元数据、手工执行
/// <c>IAuthorizationService.AuthorizeAsync</c> 也返回 <c>Succeeded=False</c>，
/// 但匿名请求打业务接口仍然 200 —— 授权中间件在这套管线里没有真正拦截。
/// 为了让「匿名不可访问业务接口」成为<b>结构性保证</b>而不是配置巧合，这里再加一层显式判定：
///
/// <list type="number">
///   <item>路径命中受保护前缀（<c>/admin</c>、<c>/api</c>）时，要求 <c>User.Identity.IsAuthenticated</c>；</item>
///   <item>端点带 <c>[AllowAnonymous]</c> 元数据（登录 / 安装向导 / 健康检查）→ 放行；</item>
///   <item>未认证 → 401 + RFC 7807 <c>ProblemDetails</c>（<c>code=UNAUTHORIZED</c>）。</item>
/// </list>
///
/// 顺序：必须挂在 <c>UseAuthentication()</c> 之后、<c>UseAuthorization()</c> 之前，
/// 且晚于 <c>UseRouting()</c>（否则读不到端点元数据，<c>[AllowAnonymous]</c> 判不出来）。
/// </summary>
public sealed class RequireAuthenticationMiddleware
{
    /// <summary>需要强制认证的路径前缀</summary>
    private static readonly string[] ProtectedPrefixes = ["/admin", "/api"];

    private readonly RequestDelegate _next;
    private readonly ILogger<RequireAuthenticationMiddleware> _logger;

    public RequireAuthenticationMiddleware(RequestDelegate next, ILogger<RequireAuthenticationMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? string.Empty;

        if (!IsProtectedPath(path))
        {
            await _next(context);
            return;
        }

        // 显式开放的端点：登录接口 / 安装向导 / 上传回调等
        if (context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() != null)
        {
            await _next(context);
            return;
        }

        // 认证中间件已跑过：这里直接用其结果
        if (context.User.Identity?.IsAuthenticated == true)
        {
            await _next(context);
            return;
        }

        // 兜底：再问一次认证服务（覆盖「认证中间件没跑」的部署情况，
        // 例如派生项目自行拼装管线时漏了 UseAuthentication）
        var result = await context.AuthenticateAsync(AuthSchemes.JwtAdmin);
        if (!result.Succeeded)
            result = await context.AuthenticateAsync(AuthSchemes.JwtApp);
        if (result.Succeeded && result.Principal != null)
        {
            context.User = result.Principal;
            await _next(context);
            return;
        }

        _logger.LogWarning("拒绝匿名访问受保护接口：{Method} {Path}", context.Request.Method, path);
        await WriteUnauthorizedAsync(context);
    }

    private static bool IsProtectedPath(string path)
        => ProtectedPrefixes.Any(p =>
            path.Equals(p, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(p + "/", StringComparison.OrdinalIgnoreCase));

    private static async Task WriteUnauthorizedAsync(HttpContext context)
    {
        if (context.Response.HasStarted) return;

        var problem = new ProblemDetails
        {
            Type = ProblemDetails.DefaultTypeFor(401),
            Title = ProblemDetails.DefaultTitleFor(401),
            Status = 401,
            Detail = "未登录或登录已失效，请重新登录",
            Code = ApiCodes.Unauthorized,
            TraceId = context.TraceIdentifier,
            Instance = context.Request.Path.Value,
#pragma warning disable SB0001 // 响应时间戳，与全局异常中间件保持一致
            Timestamp = DateTime.UtcNow,
#pragma warning restore SB0001
        };

        context.Response.StatusCode = 401;
        context.Response.ContentType = "application/problem+json; charset=utf-8";
        await context.Response.WriteAsJsonAsync(problem);
    }
}
