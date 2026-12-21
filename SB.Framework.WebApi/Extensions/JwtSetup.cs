using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using SB.Framework.Core;
using SB.Framework.Core.Authentication;
using SB.Framework.Models;
using SB.Framework.Services;

namespace SB.Framework.WebApi.Extensions;

/// <summary>
/// 鉴权双轨（docs/API_REDESIGN_PLAN.md §3）：
/// <list type="table">
///   <item><term><c>JwtAdmin</c></term><description><c>/admin</c> 管理面专用（后台 token）</description></item>
///   <item><term><c>JwtApp</c></term><description><c>/api</c> 用户面专用（H5 / App / 第三方）</description></item>
/// </list>
/// 两套 <b>独立的 Issuer / Audience / Key</b>，<b>token 不可跨面使用</b>：
/// 拿后台 token 调用户接口（或反过来）会因受众/签名校验失败而 401。
///
/// <c>JwtApp</c> 额外做<b>单点登录 + 在线踢人</b>（§3.5）：每请求校验
/// ① 签名/过期（框架内置）→ ② 会话表里该账号当前 Jti 是否就是本次 token →
/// ③ <c>TokenVersion</c> 是否一致（账号级硬失效兜底）。
/// 会话读取走 <see cref="IAppSessionValidator"/> 抽象（定义在 Core），由业务层实现，
/// 保持 WebApi/Core 不反向依赖 SB.Framework.Services。
/// </summary>
public static class JwtSetup
{
    public static IServiceCollection AddJwtAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        System.Reflection.Assembly jwtToken = System.Reflection.Assembly.Load("SB.Framework.Core");
        var jwtTokenAssembly = jwtToken.ExportedTypes.Where(t => t.Name == "JwtToken").FirstOrDefault();
        services.AddSingleton(jwtTokenAssembly!);

        services
            .AddAuthentication(AuthSchemes.JwtAdmin)
            .AddJwtBearer(AuthSchemes.JwtAdmin, options =>
            {
                IConfigurationSection jwtConfig = configuration.GetSection("JwtAdmin");
                jwtConfig.Bind(options);

                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = jwtConfig["Issuer"],
                    ValidAudience = jwtConfig["Audience"],
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtConfig["Key"]!)),
                    // 默认 5 分钟时钟偏移对短周期 token 太宽，统一收紧到 1 分钟
                    ClockSkew = TimeSpan.FromMinutes(1),
                };

                options.Events = new JwtBearerEvents
                {
                    OnMessageReceived = context =>
                    {
                        // 开发万能 Key 优先：直接在认证层认下身份并经 context.Success() 短路，
                        // 这样 [Authorize(AuthenticationSchemes = ...)] 的 handler 会复用该 principal
                        // （中间件里提前设置 context.User 会被授权阶段的认证覆盖掉）。
                        if (DevAccessKeyMatcher.TryAccept(context)) return Task.CompletedTask;                        var task = HandleApiKey(context);
                        UseQueryAccessTokenForWebSocket(context);
                        return task;
                    },
                    // 黑名单校验：退出登录的 token 在此被拒绝（与 JwtApp 的会话校验同位置）
                    OnTokenValidated = async context =>
                    {
                        // 开发万能 Key 已注入身份 → 不做黑名单校验。
                        // API Key（sk_）路径在 OnMessageReceived 里 context.Success() 短路，
                        // 根本不会进入 OnTokenValidated，无需额外判断。
                        if (context.HttpContext.Items[DevKeyItem] is true) return;

                        var blacklistService = context.HttpContext.RequestServices
                            .GetService(typeof(AdminTokenBlacklistService)) as AdminTokenBlacklistService;
                        if (blacklistService == null) return; // 未注册 → 不做黑名单校验

                        // 从 Authorization header 提取原始 token
                        var authHeader = context.Request.Headers["Authorization"].ToString();
                        if (string.IsNullOrWhiteSpace(authHeader) ||
                            !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                            return;

                        var token = authHeader["Bearer ".Length..].Trim();
                        if (string.IsNullOrEmpty(token)) return;

                        // 校验黑名单：命中即拒绝（与 JwtApp 会话失效提示风格一致）
                        if (await blacklistService.IsBlacklistedAsync(token))
                        {
                            context.Fail("登录已失效，请重新登录");
                        }
                    },
                    // 失败时统一返回 ProblemDetails（默认是空 401，前端无法分支）
                    OnChallenge = JwtFailureResponder.OnChallengeAsync,
                    OnForbidden = JwtFailureResponder.OnForbiddenAsync,
                };
            });

        services
            .AddAuthentication()
            .AddJwtBearer(AuthSchemes.JwtApp, options =>
            {
                // 配置键兼容：优先 JwtApp，回退旧名 JwtApi（配置节迁移期）
                IConfigurationSection jwtConfig = configuration.GetSection("JwtApp");
                if (string.IsNullOrEmpty(jwtConfig["Key"]))
                    jwtConfig = configuration.GetSection("JwtApi");
                if (string.IsNullOrEmpty(jwtConfig["Key"]))
                    throw new InvalidOperationException("缺少 JwtApp（或旧名 JwtApi）鉴权配置：Key/Issuer/Audience/Expires");
                jwtConfig.Bind(options);

                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = jwtConfig["Issuer"],
                    ValidAudience = jwtConfig["Audience"],
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtConfig["Key"]!)),
                    ClockSkew = TimeSpan.FromMinutes(1),
                };

                options.Events = new JwtBearerEvents
                {
                    // ② 会话有效性 + ③ TokenVersion：单点登录 / 在线踢人的执行点
                    OnTokenValidated = async context =>
                    {
                        // 开发万能 Key 已注入身份 → 不做会话校验
                        if (context.HttpContext.Items[DevKeyItem] is true) return;

                        var validator = context.HttpContext.RequestServices.GetService<IAppSessionValidator>();
                        if (validator == null) return; // 未安装 / 未注册 → 不做会话校验

                        var (ok, reason) = await validator.ValidateAsync(context.HttpContext, context.Principal!);
                        if (!ok)
                            context.Fail(reason ?? "登录已失效，请重新登录");
                    },
                    OnMessageReceived = context =>
                    {
                        // 开发万能 Key 优先：直接在认证层认下身份并经 context.Success() 短路，
                        // 这样 [Authorize(AuthenticationSchemes = ...)] 的 handler 会复用该 principal
                        // （中间件里提前设置 context.User 会被授权阶段的认证覆盖掉）。
                        if (DevAccessKeyMatcher.TryAccept(context)) return Task.CompletedTask;
                        var task = HandleApiKey(context);
                        UseQueryAccessTokenForWebSocket(context);
                        return task;
                    },
                    OnChallenge = JwtFailureResponder.OnChallengeAsync,
                    OnForbidden = JwtFailureResponder.OnForbiddenAsync,
                };
            });

        // ── 默认方案配置（踩坑记录）────────────────────────────────────────────
        // 1) AddAuthentication(string) 会覆盖 DefaultScheme。两套 scheme 各调一次时，
        //    后一次会把默认方案改成 JwtApp —— UseAuthentication() 去认证 JwtApp 拿不到
        //    JwtAdmin 的 token，已认证的 principal 会被清空，表现为「token 正确也 401」。
        // 2) 反过来，默认方案只留一个时，[Authorize(Policy=...)] 若没显式指定 scheme
        //    也会拿错结果。所以这里统一定义：
        //      · DefaultScheme/DefaultChallengeScheme = JwtAdmin（管理面为主）
        //      · DefaultPolicy = 「任一 scheme 认证通过即可」→ 不写 Policy 的 [Authorize] 行为可预期
        services.Configure<AuthenticationOptions>(o =>
        {
            o.DefaultScheme = AuthSchemes.JwtAdmin;
            o.DefaultChallengeScheme = AuthSchemes.JwtAdmin;
        });

        // 会话校验默认实现（空实现）；业务层注册 IAppSessionValidator 实现来覆盖
        services.TryAddSingleton<IAppSessionValidator, NoopAppSessionValidator>();


        return services;
    }

    /// <summary>DevAccessKey 中间件写入 HttpContext.Items 的标记键</summary>
    public const string DevKeyItem = "DevAccessKey";

    /// <summary>
    /// API Key 认证 — 在 JWT 验证前拦截。请求带 <c>Authorization: Bearer sk_…</c> 时，
    /// 交给功能包提供的 <see cref="IApiKeyAuthenticator"/> 校验（含失败节流 / 审计 / 归属账号状态校验）。
    /// 功能包未加载时本方法无副作用，交回 JWT 校验。
    /// </summary>
    private static Task HandleApiKey(MessageReceivedContext context)
    {
        var authenticator = context.HttpContext.RequestServices
            .GetService(typeof(IApiKeyAuthenticator)) as IApiKeyAuthenticator;
        if (authenticator == null) return Task.CompletedTask;

        var result = authenticator.Resolve(context.HttpContext, context.Scheme.Name);
        if (result.Outcome == ApiKeyOutcome.Authenticated)
        {
            context.Principal = result.Principal;
            context.Success();
        }
        else if (result.Outcome == ApiKeyOutcome.Invalid)
        {
            context.Fail(result.FailReason ?? "无效的 API Key");
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// WebSocket 握手鉴权 — 浏览器原生 WebSocket 无法设置 Authorization 头，
    /// 只能把 JWT 放在 query string 的 access_token 里。仅在「ws 升级请求」且 API Key 未接管、
    /// token 仍为空时使用。限定 ws 是为安全：普通 HTTP 请求不允许 URL 携带 token。
    /// </summary>
    private static void UseQueryAccessTokenForWebSocket(MessageReceivedContext context)
    {
        if (context.Result != null || !string.IsNullOrEmpty(context.Token))
            return;
        var req = context.Request;
        if (!req.Headers.TryGetValue("Upgrade", out var upgrade) ||
            !string.Equals(upgrade.ToString(), "websocket", StringComparison.OrdinalIgnoreCase))
            return;

        string accessToken = req.Query["access_token"].ToString();
        if (!string.IsNullOrEmpty(accessToken))
            context.Token = accessToken;
    }
}

/// <summary>
/// 认证失败统一响应：401 / 403 都返回 RFC 7807 ProblemDetails，
/// 不再让默认中间件写出空 body（前端无法据此跳登录 / 提示原因）。
/// </summary>
internal static class JwtFailureResponder
{
    public static Task OnChallengeAsync(JwtBearerChallengeContext context)
    {
        context.HandleResponse(); // 阻止默认空响应        if (context.Response.HasStarted)
            return Task.CompletedTask;
        var (code, detail) = ResolveChallenge(context);
        return ProblemWriter.WriteAsync(context.HttpContext, StatusCodes.Status401Unauthorized, code, detail);
    }

    public static Task OnForbiddenAsync(ForbiddenContext context)
        => ProblemWriter.WriteAsync(context.HttpContext,
            StatusCodes.Status403Forbidden, ApiCodes.Forbidden, "没有权限执行此操作");

    private static (string Code, string Detail) ResolveChallenge(JwtBearerChallengeContext context)
    {
        var ex = context.AuthenticateFailure;
        return ex switch
        {
            SecurityTokenExpiredException => (ApiCodes.TokenExpired, "登录已过期，请重新登录"),
            SecurityTokenInvalidSignatureException => (ApiCodes.Unauthorized, "令牌签名无效，请重新登录"),
            SecurityTokenInvalidAudienceException => (ApiCodes.WrongAudience, "令牌不属于当前访问面，请重新登录"),
            SecurityTokenInvalidIssuerException => (ApiCodes.WrongAudience, "令牌不属于当前访问面，请重新登录"),
            // OnTokenValidated 里 context.Fail("…") 的原因（会话被顶掉 / 被踢 / 版本号不符）在这里
            { } => (ApiCodes.SessionRevoked, ex.Message),
            null => (ApiCodes.Unauthorized, "未登录或缺少令牌"),
        };
    }
}

/// <summary>ProblemDetails 写法（认证层与框架中间件共用同一格式）。</summary>
internal static class ProblemWriter
{
    public static async Task WriteAsync(HttpContext http, int status, string code, string detail)
    {        if (http.Response.HasStarted) return;

        http.Response.StatusCode = status;
        http.Response.ContentType = "application/problem+json; charset=utf-8";

        var problem = new ProblemDetails
        {
            Type = ProblemDetails.DefaultTypeFor(status),
            Title = ProblemDetails.DefaultTitleFor(status),
            Status = status,
            Detail = detail,
            Code = code,
            TraceId = http.TraceIdentifier,
            Instance = http.Request.Path.Value,
#pragma warning disable SB0001 // 响应时间戳，与框架中间件保持一致
            Timestamp = DateTime.UtcNow,
#pragma warning restore SB0001
        };

        await http.Response.WriteAsJsonAsync(problem);
    }
}
