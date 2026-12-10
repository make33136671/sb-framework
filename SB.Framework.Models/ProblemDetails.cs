using System.Text.Json.Serialization;

namespace SB.Framework.Models;

/// <summary>
/// RFC 7807 <c>ProblemDetails</c> 的框架落点 —— <b>唯一</b>的失败响应形态
/// （取代已删除的 <c>Result.Fail</c> / <c>200 + code:-1</c>）。
///
/// <code>
/// {
///   "type":   "https://httpstatuses.io/409",
///   "title":  "冲突",
///   "status": 409,
///   "detail": "用户名已存在",              // 面向用户（中文），前端直接展示
///   "code":   "CONFLICT",                  // 面向程序（稳定枚举，见 ApiCodes），前端据此分支
///   "traceId":"00-4bf92f...-01",           // 排障：与日志 / Seq 关联
///   "instance":"/admin/members",           // 出问题的请求路径
///   "timestamp":"2026-12-08T10:00:00Z"     // UTC 时间
/// }
/// </code>
///
/// 约定：
/// <list type="bullet">
/// <item><b>detail 给人看，code 给机器看</b>；前端不要拿 detail 做字符串匹配。</item>
/// <item>所有 4xx/5xx 都由 <c>GlobalExceptionMiddleware</c> 生成，controller 不手写。</item>
/// <item><c>type</c> 用 httpstatuses.io 通用 URI，不维护自有错误类型命名空间。</item>
/// </list>
/// </summary>
public class ProblemDetails
{
    /// <summary>问题类型 URI（默认为 httpstatuses.io 对应状态码）</summary>
    [JsonPropertyName("type")]
    public string? Type { get; set; }

    /// <summary>简短类别（中文），如「校验失败」「资源不存在」</summary>
    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    /// <summary>HTTP 状态码（与响应行一致）</summary>
    [JsonPropertyName("status")]
    public int Status { get; set; }

    /// <summary>面向用户的详细说明（中文）</summary>
    [JsonPropertyName("detail")]
    public string? Detail { get; set; }

    /// <summary>机器可读错误码（见 <see cref="ApiCodes"/>），前端分支的唯一依据</summary>
    [JsonPropertyName("code")]
    public string Code { get; set; } = "";

    /// <summary>链路追踪 id（W3C traceparent），用于对齐日志</summary>
    [JsonPropertyName("traceId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TraceId { get; set; }

    /// <summary>出问题的请求路径</summary>
    [JsonPropertyName("instance")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Instance { get; set; }

    /// <summary>发生时间（UTC，ISO 8601）</summary>
    [JsonPropertyName("timestamp")]
    public DateTime Timestamp { get; set; }

    /// <summary>字段级明细（模型校验失败时形如 <c>{"username":["必填"]}</c>）；无则为 null</summary>
    [JsonPropertyName("errors")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IDictionary<string, string[]>? Errors { get; set; }

    /// <summary>状态码 → 中文类别标题</summary>
    public static string DefaultTitleFor(int status) => status switch
    {
        400 => "请求无效",
        401 => "未认证",
        403 => "无权限",
        404 => "资源不存在",
        405 => "方法不允许",
        409 => "冲突",
        415 => "媒体类型不支持",
        422 => "业务规则不允许",
        429 => "请求过于频繁",
        >= 500 => "服务器内部错误",
        _ => "请求失败",
    };

    /// <summary>问题类型 URI</summary>
    public static string DefaultTypeFor(int status) => $"https://httpstatuses.io/{status}";

    /// <summary>从 <see cref="ApiException"/> 构造</summary>
    public static ProblemDetails FromException(ApiException ex, string? traceId = null, string? instance = null)
        => new()
        {
            Type = DefaultTypeFor(ex.StatusCode),
            Title = DefaultTitleFor(ex.StatusCode),
            Status = ex.StatusCode,
            Detail = ex.Message,
            Code = ex.Code,
            TraceId = traceId,
            Instance = instance,
#pragma warning disable SB0001 // Models 层不依赖 Core（AppTime 在 SB.Framework.Core），这里只做响应体时间戳
            Timestamp = DateTime.UtcNow,
#pragma warning restore SB0001
            Errors = ex.Extensions != null && ex.Extensions.TryGetValue("errors", out var errs)
                ? errs as IDictionary<string, string[]>
                : null,
        };
}
