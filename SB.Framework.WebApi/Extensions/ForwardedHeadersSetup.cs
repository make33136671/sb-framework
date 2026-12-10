using Microsoft.AspNetCore.HttpOverrides;
using SB.Framework.Core;
using System.Net;

namespace SB.Framework.WebApi.Extensions;

/// <summary>
/// 反向代理头解析（X-Forwarded-*）。
///
/// 背景（见 docs/API_REDESIGN_PLAN.md §4）：nginx 默认 <c>proxy_set_header Host $host;</c>，
/// 而 nginx 的 <c>$host</c> **不含端口**（<c>$http_host</c> 才含），于是后端拿到的 Host
/// 是 <c>192.168.2.110</c> 而不是 <c>192.168.2.110:9200</c>，拼出来的绝对 URL 丢端口，
/// 静态资源/回调地址一丢端口就撞到别的站点。
///
/// 修复分两层：
/// 1. <b>声明式优先</b>（<see cref="AppSettings.ServerUrl"/>）：配了就直接用，不做任何 header 解析；
/// 2. <b>header 兜底</b>（本中间件）：正确消费 X-Forwarded-Host / X-Forwarded-Port / X-Forwarded-Proto，
///    让 <c>Request.Scheme</c> / <c>Request.Host</c> 还原成外部客户端看到的样子。
///
/// 安全：只信任显式配置的代理地址（<c>AppSettings.ForwardedHeaders.KnownProxies</c>），
/// 不信任任意 X-Forwarded-* 头，防止外部伪造 Host / 来源 IP。
/// 未配置任何 KnownProxies 时退化为"只信任环回地址"（容器内 nginx → 127.0.0.1 的典型部署）。
/// </summary>
public static class ForwardedHeadersSetup
{
    public static IServiceCollection AddForwardedHeaders(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = AppGlobal.AppSettings?.ForwardedHeaders;

        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders =
                ForwardedHeaders.XForwardedFor |
                ForwardedHeaders.XForwardedHost |
                ForwardedHeaders.XForwardedProto;

            // 默认只信一环代理；若链路是 CDN → nginx → app，需要按部署配置调整
            options.ForwardLimit = settings?.ForwardLimit is > 0 ? settings.ForwardLimit : 1;

            // ASP.NET Core 默认已信任 loopback，显式清空后按声明重建，避免"想收紧却收不紧"
            if (settings?.KnownProxies is { Count: > 0 })
            {
                options.KnownProxies.Clear();
                foreach (var raw in settings.KnownProxies)
                {
                    if (IPAddress.TryParse(raw, out var ip))
                    {
                        options.KnownProxies.Add(ip);
                    }
                }
            }

            if (settings?.KnownNetworks is { Count: > 0 })
            {
                options.KnownNetworks.Clear();
                foreach (var raw in settings.KnownNetworks)
                {
                    var parsed = Microsoft.AspNetCore.HttpOverrides.IPNetwork.Parse(raw);
                    options.KnownNetworks.Add(parsed);
                }
            }
        });

        return services;
    }

    /// <summary>
    /// 挂载中间件。必须在 UseRouting / 认证 / 任何读取 Request.Host 的逻辑之前、
    /// 且在 UseSerilogRequestLogging 之前（让日志记到真实来源 IP）。
    /// </summary>
    public static WebApplication UseForwardedHeadersSetup(this WebApplication app)
    {
        app.UseForwardedHeaders();
        return app;
    }
}
