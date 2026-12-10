using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SB.Framework.Core;
using SB.Framework.WebApi.Extensions;

namespace SB.Framework.WebApi.Middleware;

/// <summary>
/// 开发调试万能 Key（docs/API_REDESIGN_PLAN.md §5）。
///
/// 请求头带 <c>X-Dev-Key: &lt;AppSettings.DevAccessKey&gt;</c> 时，<b>直接注入超管身份</b>，
/// 旁路 JWT / scope / 限流 / 审计 —— 恢复「一行配置直接能用」的调试体验。
///
/// 双保险（任一不满足即<b>完全无效</b>）：
/// <list type="number">
///   <item><c>AppSettings.DevAccessKey</c> 必须非空（默认空 = 关闭）；</item>
///   <item><c>ASPNETCORE_ENVIRONMENT != Production</c>（生产环境即使误配也不生效）。</item>
/// </list>
/// 启用时启动日志会打 <c>WARN</c>，避免「以为关了其实开着」。
///
/// 与 <c>sk_</c> god key（SB.Feature.AccessToken 的 FullAccess）是两条独立通道：
/// 后者是给 Agent/MCP 的正式能力，本 Key 只用于开发调试。
/// </summary>
public sealed class DevAccessKeyMiddleware
{
    public const string HeaderName = "X-Dev-Key";

    private readonly RequestDelegate _next;
    private readonly ILogger<DevAccessKeyMiddleware> _logger;
    private readonly IHostEnvironment _env;

    public DevAccessKeyMiddleware(RequestDelegate next, ILogger<DevAccessKeyMiddleware> logger, IHostEnvironment env)
    {
        _next = next;
        _logger = logger;
        _env = env;
    }

    /// <summary>是否处于「可启用」状态（非生产 + 已配置）。启动时打 WARN 用。</summary>
    public static bool IsEnabled(IHostEnvironment env)
        => !env.IsProduction() && !string.IsNullOrWhiteSpace(AppGlobal.AppSettings?.DevAccessKey);

    public async Task InvokeAsync(HttpContext context)
    {
        if (!IsEnabled(_env) ||
            !context.Request.Headers.TryGetValue(HeaderName, out var provided) ||
            !Equals(provided.ToString(), AppGlobal.AppSettings.DevAccessKey))
        {
            await _next(context);
            return;
        }

        // 命中：注入超管身份（字段与后台 JWT 一致：Id / Username / 角色键）
        var claims = new List<Claim>
        {
            new("Id", "0"),
            new(ClaimTypes.NameIdentifier, "0"),
            new("Username", "__dev__"),
            new(ClaimTypes.Name, "__dev__"),
            new("RoleKey", "super"),
            new("DevAccess", "true"),
        };
        context.User = new ClaimsPrincipal(new ClaimsIdentity(claims, AuthSchemes.JwtAdmin));
        context.Items["DevAccessKey"] = true;

        _logger.LogDebug("DevAccessKey 命中原请求 {Method} {Path}", context.Request.Method, context.Request.Path);
        await _next(context);
    }
}
