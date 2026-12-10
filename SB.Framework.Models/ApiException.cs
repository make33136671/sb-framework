namespace SB.Framework.Models;

/// <summary>
/// 业务异常 —— 唯一的「失败」表达方式（取代已删除的 <c>Result.Fail</c>）。
///
/// 设计要点（docs/API_REDESIGN_PLAN.md §2.2）：
/// <list type="bullet">
/// <item>业务代码<b>只 throw</b>，绝不在 controller 里手写 <c>StatusCode(400, ...)</c>；</item>
/// <item>由全局 <c>GlobalExceptionMiddleware</c> 统一映射成 RFC 7807 <c>ProblemDetails</c>；</item>
/// <item><see cref="Code"/> 是<b>机器可读</b>的稳定枚举（见 <see cref="ApiCodes"/>），
/// <see cref="Exception.Message"/> 是<b>面向用户</b>的中文文案，前端只展示、不据此判断。</item>
/// </list>
///
/// 用法：
/// <code>
/// throw new ApiException(ApiCodes.MemberUsernameTaken, "用户名已存在", StatusCodes.Status409Conflict);
/// // 或者用语义化快捷构造：
/// throw ApiException.NotFound("成员不存在");
/// throw ApiException.Validation("用户名不能为空");
/// </code>
/// </summary>
public class ApiException : Exception
{
    /// <summary>机器可读错误码（默认按 HTTP 状态码推导，见 <see cref="ApiCodes"/>）</summary>
    public string Code { get; }

    /// <summary>HTTP 状态码（严格 RESTful：业务失败也给 4xx，绝不用 200 + code:-1）</summary>
    public int StatusCode { get; }

    /// <summary>可选的附加信息，序列化到 ProblemDetails 的 <c>extensions</c>（如字段级校验明细）</summary>
    public IDictionary<string, object?>? Extensions { get; }

    public ApiException(string code, string message, int statusCode = StatusCodes.Status400BadRequest,
        IDictionary<string, object?>? extensions = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = string.IsNullOrWhiteSpace(code) ? DefaultCodeFor(statusCode) : code;
        StatusCode = statusCode;
        Extensions = extensions;
    }

    // ── 语义化快捷构造 ──────────────────────────────────────────
    /// <summary>400 请求体结构非法</summary>
    public static ApiException BadRequest(string message)
        => new(ApiCodes.BadRequest, message, StatusCodes.Status400BadRequest);

    /// <summary>400 参数校验失败</summary>
    public static ApiException Validation(string message)
        => new(ApiCodes.ValidationFailed, message, StatusCodes.Status400BadRequest);

    /// <summary>401 未认证</summary>
    public static ApiException Unauthorized(string message = "未登录或登录已失效", string? code = null)
        => new(code ?? ApiCodes.Unauthorized, message, StatusCodes.Status401Unauthorized);

    /// <summary>403 已认证但无权限</summary>
    public static ApiException Forbidden(string message = "没有权限执行此操作")
        => new(ApiCodes.Forbidden, message, StatusCodes.Status403Forbidden);

    /// <summary>404 资源不存在</summary>
    public static ApiException NotFound(string message = "资源不存在")
        => new(ApiCodes.NotFound, message, StatusCodes.Status404NotFound);

    /// <summary>409 资源状态冲突</summary>
    public static ApiException Conflict(string message, string? code = null)
        => new(code ?? ApiCodes.Conflict, message, StatusCodes.Status409Conflict);

    /// <summary>422 参数合法但业务规则不允许</summary>
    public static ApiException BusinessRule(string message, string? code = null)
        => new(code ?? ApiCodes.BusinessRuleViolation, message, StatusCodes.Status422UnprocessableEntity);

    /// <summary>429 限流</summary>
    public static ApiException TooManyRequests(string message = "操作过于频繁，请稍后再试")
        => new(ApiCodes.TooManyRequests, message, StatusCodes.Status429TooManyRequests);

    /// <summary>按 HTTP 状态码推导的兜底错误码</summary>
    public static string DefaultCodeFor(int statusCode) => statusCode switch
    {
        StatusCodes.Status400BadRequest => ApiCodes.BadRequest,
        StatusCodes.Status401Unauthorized => ApiCodes.Unauthorized,
        StatusCodes.Status403Forbidden => ApiCodes.Forbidden,
        StatusCodes.Status404NotFound => ApiCodes.NotFound,
        StatusCodes.Status409Conflict => ApiCodes.Conflict,
        StatusCodes.Status415UnsupportedMediaType => ApiCodes.UnsupportedMediaType,
        StatusCodes.Status422UnprocessableEntity => ApiCodes.BusinessRuleViolation,
        StatusCodes.Status429TooManyRequests => ApiCodes.TooManyRequests,
        _ => ApiCodes.InternalError,
    };
}

/// <summary>
/// <see cref="ApiException"/> 构造需要 <c>Microsoft.AspNetCore.Http.StatusCodes</c>，
/// 但 Models 层不引用 ASP.NET Core（保持模型层纯净，可被非 Web 项目引用）。
/// 这里用常量类替代，数值与 ASP.NET Core 完全一致。
/// </summary>
internal static class StatusCodes
{
    public const int Status400BadRequest = 400;
    public const int Status401Unauthorized = 401;
    public const int Status403Forbidden = 403;
    public const int Status404NotFound = 404;
    public const int Status409Conflict = 409;
    public const int Status415UnsupportedMediaType = 415;
    public const int Status422UnprocessableEntity = 422;
    public const int Status429TooManyRequests = 429;
    public const int Status500InternalServerError = 500;
}
