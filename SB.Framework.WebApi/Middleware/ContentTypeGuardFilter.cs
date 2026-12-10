using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Net.Http.Headers;
using System.Text.Json;

namespace SB.Framework.WebApi.Middleware;

/// <summary>
/// Content-Type 守卫（运行时第 3 道 AI 约束，docs/API_REDESIGN_PLAN.md §6 第 3 条）。
///
/// 背景：历史上最典型的 bug 是前后端 Content-Type 不一致 —— 后端 <c>[FromBody]</c> 期待 JSON，
/// 前端却发了 <c>application/x-www-form-urlencoded</c>，模型绑定拿到 null，接口报「账号密码错误」，
/// 排查方向完全跑偏。
///
/// 本过滤器在模型绑定<b>之前</b>工作，按 action 的参数形状判定唯一合法的 Content-Type：
/// <list type="bullet">
///   <item>含 <c>IFormFile/IFormFileCollection</c> 或 <c>[FromForm]</c> → 必须是 <c>multipart/form-data</c>，否则 <b>415</b>；</item>
///   <item>含 <c>[FromBody]</c> 或复杂类型参数（且非 GET/HEAD/DELETE）→ 必须是 <c>application/json</c>，否则 <b>415</b>；</item>
///   <item>其余（全部走 query / 路由参数）→ 不校验。</item>
/// </list>
/// 拒绝时返回 RFC 7807 ProblemDetails，<c>code = UNSUPPORTED_MEDIA_TYPE</c>，并明确写出「应该用什么」，
/// 让 AI 与人都能一眼看懂，而不是在业务层猜 null。
///
/// 注意：<c>[ApiController]</c> 会在过滤器<b>之前</b>先做一次 Content-Type 检查，
/// 某些情况下 415 由它先返回（body 是 framework 默认的 ProblemDetails，字段齐全但没有 <c>code</c>）。
/// 前端按 <c>status === 415</c> 分支即可，两种来源都是合法 ProblemDetails。
/// </summary>
public class ContentTypeGuardFilter : IActionFilter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public void OnActionExecuting(ActionExecutingContext context)
    {
        var http = context.HttpContext;
        var method = http.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method))
            return;

        // 没有请求体 => 不约束 Content-Type
        if (http.Request.ContentLength is null or 0 && !http.Request.Headers.ContainsKey(HeaderNames.TransferEncoding))
            return;

        var parameters = context.ActionDescriptor.Parameters;
        var hasFormFile = parameters.Any(p => typeof(IFormFile).IsAssignableFrom(p.ParameterType)
                                              || typeof(IFormFileCollection).IsAssignableFrom(p.ParameterType)
                                              || typeof(IFormCollection).IsAssignableFrom(p.ParameterType));

        var hasFromFormAttr = parameters.Any(p => p.BindingInfo?.BindingSource == BindingSource.Form);
        var hasFromBodyAttr = parameters.Any(p => p.BindingInfo?.BindingSource == BindingSource.Body);
        var hasComplexBody = parameters.Any(p =>
            p.BindingInfo?.BindingSource == null
            && !IsSimpleType(p.ParameterType));

        var contentType = http.Request.ContentType ?? "";
        var mediaType = contentType.Split(';')[0].Trim().ToLowerInvariant();

        // ① 上传类：必须 multipart/form-data
        if (hasFormFile || hasFromFormAttr)
        {
            if (mediaType is not ("multipart/form-data" or "multipart/mixed"))
            {
                Reject(context, "该接口需要上传文件（multipart/form-data）", "multipart/form-data");
                return;
            }
            return;
        }

        // ② JSON 体类：必须 application/json（含 +json 后缀）
        if ((hasFromBodyAttr || hasComplexBody) && method is not "DELETE")
        {
            var isJson = mediaType == "application/json" || mediaType.EndsWith("+json", StringComparison.Ordinal)
                         || mediaType == "text/json";
            // 空体（比如 POST 无参动作带 Content-Length: 0 已在上方被拦）不做事
            if (!isJson)
            {
                Reject(context, "该接口只接受 JSON 请求体（application/json）", "application/json");
                return;
            }
        }
    }

    public void OnActionExecuted(ActionExecutedContext context) { }

    private static void Reject(ActionExecutingContext context, string detail, string requiredType)
    {
        var http = context.HttpContext;
        var actual = http.Request.ContentType ?? "(未提供)";
        var status = StatusCodes.Status415UnsupportedMediaType;

        context.Result = new ContentResult
        {
            StatusCode = status,
            ContentType = "application/problem+json; charset=utf-8",
            Content = JsonSerializer.Serialize(new
            {
                type = $"https://httpstatuses.io/{status}",
                title = "媒体类型不支持",
                status,
                detail = $"{detail}，实际收到：{actual}",
                code = SB.Framework.Models.ApiCodes.UnsupportedMediaType,
                traceId = http.TraceIdentifier,
                instance = http.Request.Path.Value,
                requiredContentType = requiredType,
                expected = requiredType,
            }, JsonOptions),
        };
    }

    /// <summary>简单类型（由路由/查询串绑定，不需要请求体）</summary>
    private static bool IsSimpleType(Type t)
    {
        var underlying = Nullable.GetUnderlyingType(t) ?? t;
        if (underlying.IsPrimitive || underlying.IsEnum)
            return true;
        if (underlying == typeof(string) || underlying == typeof(decimal)
            || underlying == typeof(DateTime) || underlying == typeof(DateTimeOffset)
            || underlying == typeof(TimeSpan) || underlying == typeof(Guid))
            return true;

        // 其他 System 命名空间下的可转换类型（DateOnly/TimeOnly/IPAddress…）
        if (underlying.Namespace == "System")
        {
            var converter = System.ComponentModel.TypeDescriptor.GetConverter(underlying);
            if (converter.CanConvertFrom(typeof(string)))
                return true;
        }
        return false;
    }
}

/// <summary>
/// 注册 <see cref="ContentTypeGuardFilter"/> 到所有控制器。
/// </summary>
public static class ContentTypeGuardSetup
{
    public static IMvcBuilder AddContentTypeGuard(this IMvcBuilder builder)
    {
        builder.AddMvcOptions(o => o.Filters.Add<ContentTypeGuardFilter>());
        return builder;
    }
}
