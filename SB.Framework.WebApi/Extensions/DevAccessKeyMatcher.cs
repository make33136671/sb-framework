using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using SB.Framework.Core;

namespace SB.Framework.WebApi.Extensions;

/// <summary>
/// 开发调试万能 Key（docs/API_REDESIGN_PLAN.md §5）在<b>认证层</b>的识别入口。
///
/// 为什么必须放在认证层而不是普通中间件：
/// <c>[Authorize(AuthenticationSchemes = "JwtAdmin")]</c> 在授权阶段会**重新执行**该方案的
/// 认证处理器，把 <c>context.User</c> 覆盖成 JWT 的结果。普通中间件里提前设置的 User 会被冲掉
/// （实测：Key 命中、User 已设，接口依旧 401）。
/// 因此在 <c>JwtBearerEvents.OnMessageReceived</c> 里认出 DevKey 后直接
/// <c>context.Success()</c>，认证处理器就会沿用这里的 principal。
///
/// 双保险（任一不满足即完全无效）：
/// <list type="number">
///   <item><c>AppSettings.DevAccessKey</c> 非空（默认空 = 关闭）；</item>
///   <item><c>ASPNETCORE_ENVIRONMENT != Production</c>。</item>
/// </list>
/// 启用时启动日志打 WARN。
/// </summary>
public static class DevAccessKeyMatcher
{
    /// <summary>请求头名</summary>
    public const string HeaderName = "X-Dev-Key";

    /// <summary>是否处于「可启用」状态：非生产 + 已配置</summary>
    public static bool IsEnabled(IHostEnvironment? env)
        => env is { } e && !e.IsProduction()
           && !string.IsNullOrWhiteSpace(AppGlobal.AppSettings?.DevAccessKey);

    /// <summary>注入超管身份（字段与后台 JWT 一致：Id / Username / 角色键）</summary>
    public static ClaimsPrincipal BuildPrincipal()
        => new(new ClaimsIdentity(new List<Claim>
        {
            new("Id", "0"),
            new(ClaimTypes.NameIdentifier, "0"),
            new("Username", "__dev__"),
            new(ClaimTypes.Name, "__dev__"),
            new("RoleKey", "super"),
            new("DevAccess", "true"),
        }, AuthSchemes.JwtAdmin));

    /// <summary>
    /// 在 JwtBearer 的 OnMessageReceived 里调用：命中则认下身份并短路认证流程。
    /// </summary>
    public static bool TryAccept(Microsoft.AspNetCore.Authentication.JwtBearer.MessageReceivedContext context)
    {
        var http = context.HttpContext;
        if (http.Items.ContainsKey(DevAccessKeyItem))
            return false; // 已由普通中间件注入过，别重复处理

        var expected = AppGlobal.AppSettings?.DevAccessKey;        if (string.IsNullOrEmpty(expected)) return false;
        if (!http.Request.Headers.TryGetValue(HeaderName, out var provided)) return false;
        if (!string.Equals(provided.ToString(), expected, StringComparison.Ordinal)) return false;

        // 生产环境即使误配也不生效
        var env = http.RequestServices.GetService(typeof(IHostEnvironment)) as IHostEnvironment;
        if (!IsEnabled(env)) return false;
        context.Principal = BuildPrincipal();
        context.Success();
        http.Items[DevAccessKeyItem] = true;
        return true;
    }

    /// <summary>标记键：HttpContext.Items 里记录「本次请求已由 DevKey 认下」</summary>
    public const string DevAccessKeyItem = "DevAccessKey";
}
