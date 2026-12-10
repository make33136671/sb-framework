using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using SB.Framework.Models;
using ProblemDetails = SB.Framework.Models.ProblemDetails;

namespace SB.Framework.WebApi.Middleware;

/// <summary>
/// 把 MVC / <c>[ApiController]</c> 的内置错误响应统一成框架的 RFC 7807 <c>ProblemDetails</c>。
///
/// 没有这一步会出现「同一框架两种错误格式」：
/// <list type="bullet">
///   <item><c>[ApiController]</c> 对模型校验失败返回 <c>ValidationProblemDetails</c>，
///     <c>type</c> 指向 Microsoft 文档站，字段名与我们的 <c>code</c> 契约不一致；</item>
///   <item>Development 环境还会回显细节。前端只认一种失败形态。</item>
/// </list>
/// 这里收口「模型校验失败」。Content-Type / 参数形状不符（415）由
/// <see cref="ContentTypeGuardFilter"/> 在模型绑定<b>之前</b>直接返回，两者用同一份 ProblemDetails 形状。
/// </summary>
public static class ApiBehaviorSetup
{
    public static IMvcBuilder AddFrameworkProblemDetails(this IMvcBuilder builder)
    {
        builder.ConfigureApiBehaviorOptions(options =>
        {
            // 模型校验失败（400）→ 我们的 ProblemDetails（含字段级 errors）
            options.InvalidModelStateResponseFactory = context =>
            {
                var problem = BuildProblem(
                    context.HttpContext, StatusCodes.Status400BadRequest,
                    ApiCodes.ValidationFailed, "请求参数校验失败");

                problem.Errors = context.ModelState
                    .Where(kv => kv.Value?.Errors.Count > 0)
                    .ToDictionary(
                        kv => kv.Key,
                        kv => kv.Value!.Errors
                            .Select(e => string.IsNullOrWhiteSpace(e.ErrorMessage) ? "格式不正确" : e.ErrorMessage)
                            .ToArray());

                return new ObjectResult(problem)
                {
                    StatusCode = StatusCodes.Status400BadRequest,
                    ContentTypes = { "application/problem+json" },
                };
            };
        });

        return builder;
    }

    /// <summary>构造框架统一格式的 ProblemDetails</summary>
    internal static ProblemDetails BuildProblem(HttpContext http, int status, string code, string detail)
        => new()
        {
            Type = ProblemDetails.DefaultTypeFor(status),
            Title = ProblemDetails.DefaultTitleFor(status),
            Status = status,
            Detail = detail,
            Code = code,
            TraceId = http.TraceIdentifier,
            Instance = http.Request.Path.Value,
#pragma warning disable SB0001 // 响应时间戳，与全局异常中间件保持一致
            Timestamp = DateTime.UtcNow,
#pragma warning restore SB0001
        };
}
