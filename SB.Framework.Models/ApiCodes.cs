namespace SB.Framework.Models;

/// <summary>
/// 业务错误码。机器可读、稳定、可枚举——前端据此分支，<b>不要</b>拿 <see cref="ApiException.Message"/> 做判断。
///
/// 约定：<c>大写下划线</c>，前缀是领域（MEMBER_/AUTH_/UPLOAD_…），
/// 落到 ProblemDetails 的 <c>code</c> 扩展字段（docs/API_REDESIGN_PLAN.md §2.2）。
/// 新增错误码必须同时补到 <c>docs/AI_API_Reference.md</c> 的错误码表。
/// </summary>
public static class ApiCodes
{
    // ── 通用 / 框架 ─────────────────────────────────────────────
    /// <summary>请求体结构非法（JSON 解析失败 / 字段类型不符）</summary>
    public const string BadRequest = "BAD_REQUEST";
    /// <summary>参数校验失败（模型校验 Attribute 不通过）</summary>
    public const string ValidationFailed = "VALIDATION_FAILED";
    /// <summary>Content-Type 与接口契约不符（期望 JSON 却发了 form-urlencoded 等）</summary>
    public const string UnsupportedMediaType = "UNSUPPORTED_MEDIA_TYPE";
    /// <summary>资源不存在</summary>
    public const string NotFound = "NOT_FOUND";
    /// <summary>资源状态冲突（重复创建 / 并发修改 / 状态机不允许）</summary>
    public const string Conflict = "CONFLICT";
    /// <summary>业务规则禁止（参数合法但业务不允许）</summary>
    public const string BusinessRuleViolation = "BUSINESS_RULE_VIOLATION";
    /// <summary>请求过于频繁（限流）</summary>
    public const string TooManyRequests = "TOO_MANY_REQUESTS";
    /// <summary>系统内部故障（绝不用于业务失败）</summary>
    public const string InternalError = "INTERNAL_ERROR";
    /// <summary>系统尚未安装完成（引导到安装向导）</summary>
    public const string SetupRequired = "SETUP_REQUIRED";

    // ── 认证 / 授权 ─────────────────────────────────────────────
    /// <summary>未提供凭证</summary>
    public const string Unauthorized = "UNAUTHORIZED";
    /// <summary>账号或密码错误</summary>
    public const string InvalidCredentials = "AUTH_INVALID_CREDENTIALS";
    /// <summary>令牌已过期</summary>
    public const string TokenExpired = "AUTH_TOKEN_EXPIRED";
    /// <summary>账号已在其他设备登录（单点登录被顶掉）</summary>
    public const string SessionReplaced = "AUTH_SESSION_REPLACED";
    /// <summary>登录已被管理员踢下线</summary>
    public const string SessionRevoked = "AUTH_SESSION_REVOKED";
    /// <summary>已认证但无权限</summary>
    public const string Forbidden = "AUTH_FORBIDDEN";
    /// <summary>账号被禁用 / 冻结</summary>
    public const string AccountDisabled = "AUTH_ACCOUNT_DISABLED";
    /// <summary>令牌不可跨面使用（后台 token 调 /api，或反之）</summary>
    public const string WrongAudience = "AUTH_WRONG_AUDIENCE";

    // ── 上传 ────────────────────────────────────────────────────
    public const string FileTooLarge = "UPLOAD_FILE_TOO_LARGE";
    public const string FileTypeNotAllowed = "UPLOAD_FILE_TYPE_NOT_ALLOWED";
    public const string ChunkNotFound = "UPLOAD_CHUNK_NOT_FOUND";
}
