using System.Text.Json;
using Microsoft.AspNetCore.RateLimiting;
using SB.Framework.Core;
using SB.Framework.Models;
using System.Threading.RateLimiting;

namespace SB.Framework.WebApi.Extensions
{
    public static class RateLimiterSetup
    {
        /// <summary>
        /// 注册登录频率限制（固定窗口策略）
        /// </summary>
        public static IServiceCollection AddLoginRateLimiter(this IServiceCollection services)
        {
            var config = AppGlobal.AppSettings.RateLimitConfig;

            services.AddRateLimiter(options =>
            {
                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

                // 开发万能 Key 旁路限流（docs/API_REDESIGN_PLAN.md §5）：带正确 X-Dev-Key 的请求不限流，
                // 否则调试时会被登录节流挡住。未配置 DevAccessKey 时该分支永不成立。
                options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
                {
                    var devKey = AppGlobal.AppSettings?.DevAccessKey;
                    var hitDevKey = !string.IsNullOrEmpty(devKey)
                                    && http.Request.Headers.TryGetValue(
                                        SB.Framework.WebApi.Middleware.DevAccessKeyMiddleware.HeaderName, out var provided)
                                    && provided.ToString() == devKey;
                    return RateLimitPartition.GetNoLimiter(hitDevKey ? "__dev_key__" : "__no_global_limit__");
                });

                options.OnRejected = async (context, cancellationToken) =>
                {
                    // 限流拒绝与业务失败同形：RFC 7807 ProblemDetails（code = TOO_MANY_REQUESTS）。
                    // 这里不 throw —— 中间件已越过全局异常处理器，直接写响应体，避免 500。
                    var problem = ProblemDetails.FromException(
                        ApiException.TooManyRequests("请求过于频繁，请稍后再试"),
                        traceId: context.HttpContext.TraceIdentifier,
                        instance: context.HttpContext.Request.Path);

                    context.HttpContext.Response.StatusCode = problem.Status;
                    context.HttpContext.Response.ContentType = "application/problem+json; charset=utf-8";
                    await context.HttpContext.Response.WriteAsync(
                        JsonSerializer.Serialize(problem, ProblemJsonOptions), cancellationToken);
                };
                options.AddFixedWindowLimiter("login", opt =>
                {
                    opt.Window = TimeSpan.FromSeconds(config.WindowSeconds);
                    opt.PermitLimit = config.PermitLimit;
                    opt.QueueLimit = 0;
                    opt.AutoReplenishment = true;
                });
            });

            return services;
        }

        /// <summary>与 <c>GlobalExceptionMiddleware</c> 保持一致的序列化口径（camelCase + 中文不转义）</summary>
        private static readonly JsonSerializerOptions ProblemJsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        };
    }
}
