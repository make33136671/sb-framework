using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using SB.Framework.Models;

namespace SB.Framework.Core.Middleware
{
    /// <summary>
    /// 全局异常 → RFC 7807 <c>ProblemDetails</c> 的<b>唯一</b>映射点
    /// （docs/API_REDESIGN_PLAN.md §2.2 / §6 第 5 条）。
    ///
    /// 映射规则：
    /// <list type="table">
    ///   <item><term>ApiException</term><description>用自带的 Code / StatusCode / Message</description></item>
    ///   <item><term>BadHttpRequestException</term><description>400（JSON 解析失败 / 请求体结构非法）</description></item>
    ///   <item><term>OperationCanceledException</term><description>408（客户端主动断开，不记 Error）</description></item>
    ///   <item><term>其它异常</term><description>500 InternalError；细节由 AppSettings.ExposeErrorDetails 控制</description></item>
    /// </list>
    ///
    /// <b>严禁</b>在 controller / service 里手写 <c>StatusCode(400, ...)</c> 或返回 <c>{code:-1}</c>，
    /// 一律 <c>throw new ApiException(...)</c>，保证前端只需处理一种失败形态。
    /// </summary>
    public class GlobalExceptionMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<GlobalExceptionMiddleware> _logger;

        /// <summary>与 MVC 输出保持一致：camelCase + 不转义中文 + 省略 null</summary>
        internal static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        public GlobalExceptionMiddleware(RequestDelegate next, ILogger<GlobalExceptionMiddleware> logger)
        {
            _next = next;
            _logger = logger;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            try
            {
                await _next(context);
            }
            catch (Exception ex)
            {
                // 响应已经开始写出（流式下载 / SSE / 已提交状态码）→ 无法改状态码，只能记日志后放弃
                if (context.Response.HasStarted)
                {
                    _logger.LogError(ex, "响应已开始写出，无法转换为 ProblemDetails：{Method} {Path}",
                        context.Request.Method, context.Request.Path);
                    throw;
                }

                var problem = BuildProblem(context, ex);
                await WriteAsync(context, problem);
            }
        }

        /// <summary>识别「请求体非法」类异常（类型名匹配，避免 Core 依赖 Web 宿主包）</summary>
        private static bool IsBadHttpRequest(Exception ex)
            => ex.GetType().FullName == "Microsoft.AspNetCore.Http.BadHttpRequestException";

        /// <summary>把任意异常翻译成 ProblemDetails</summary>
        internal static ProblemDetails BuildProblem(HttpContext context, Exception ex)
        {
            var traceId = Activity.Current?.Id ?? context.TraceIdentifier;
            var path = context.Request.Path.Value;

            switch (ex)
            {
                case ApiException apiEx:
                    return ProblemDetails.FromException(apiEx, traceId, path);

                // ASP.NET Core 在 JSON 反序列化失败（请求体非法）时抛出它
                case Exception bad when IsBadHttpRequest(bad):
                    return new ProblemDetails
                    {
                        Type = ProblemDetails.DefaultTypeFor(StatusCodes.Status400BadRequest),
                        Title = ProblemDetails.DefaultTitleFor(StatusCodes.Status400BadRequest),
                        Status = StatusCodes.Status400BadRequest,
                        Detail = "请求体格式非法：" + bad.Message,
                        Code = ApiCodes.BadRequest,
                        TraceId = traceId,
                        Instance = path,
#pragma warning disable SB0001 // 与 MVC 序列化保持一致的最小改动点
                        Timestamp = DateTime.UtcNow,
#pragma warning restore SB0001
                    };

                // 客户端断开 / 请求超时：不是服务端故障
                case OperationCanceledException when context.RequestAborted.IsCancellationRequested:
                    return new ProblemDetails
                    {
                        Type = ProblemDetails.DefaultTypeFor(StatusCodes.Status408RequestTimeout),
                        Title = "请求已取消",
                        Status = StatusCodes.Status408RequestTimeout,
                        Detail = "客户端已断开连接",
                        Code = "REQUEST_CANCELLED",
                        TraceId = traceId,
                        Instance = path,
#pragma warning disable SB0001
                        Timestamp = DateTime.UtcNow,
#pragma warning restore SB0001
                    };

                default:
                    // 是否在响应中包含 ex.Message 由 AppSettings.ExposeErrorDetails 控制（默认 false，安全）。
                    // 堆栈只进日志，绝不出现在响应里。
                    var exposeDetails = AppGlobal.AppSettings?.ExposeErrorDetails ?? false;
                    return new ProblemDetails
                    {
                        Type = ProblemDetails.DefaultTypeFor(StatusCodes.Status500InternalServerError),
                        Title = ProblemDetails.DefaultTitleFor(StatusCodes.Status500InternalServerError),
                        Status = StatusCodes.Status500InternalServerError,
                        Detail = exposeDetails ? $"服务器内部错误: {ex.Message}" : "服务器内部错误",
                        Code = ApiCodes.InternalError,
                        TraceId = traceId,
                        Instance = path,
#pragma warning disable SB0001
                        Timestamp = DateTime.UtcNow,
#pragma warning restore SB0001
                    };
            }
        }

        private async Task WriteAsync(HttpContext context, ProblemDetails problem)
        {
            // 只有 5xx 与未预期异常才记 Error；4xx 业务失败记 Warning（带 code，便于统计）
            if (problem.Status >= 500)
                _logger.LogError("请求 {Method} {Path} 失败 {Status} {Code}: {Detail}",
                    context.Request.Method, context.Request.Path, problem.Status, problem.Code, problem.Detail);
            else
                _logger.LogWarning("请求 {Method} {Path} 业务失败 {Status} {Code}: {Detail}",
                    context.Request.Method, context.Request.Path, problem.Status, problem.Code, problem.Detail);

            // 响应尚未开始写出，状态码与头都可以安全重置（Clear 不属于共享框架，直接赋值）
            context.Response.StatusCode = problem.Status;
            context.Response.ContentType = "application/problem+json; charset=utf-8";

            var json = JsonSerializer.Serialize(problem, JsonOptions);
            await context.Response.WriteAsync(json);
        }
    }
}
