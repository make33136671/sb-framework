namespace SB.Framework.WebApi.Extensions;

/// <summary>
/// 认证方案名常量 —— 两套鉴权严格隔离，<b>token 不可跨面使用</b>
/// （docs/API_REDESIGN_PLAN.md §3）。
///
/// <list type="table">
///   <item><term><c>JwtAdmin</c></term><description><c>/admin</c> 管理面专用（后台 token）</description></item>
///   <item><term><c>JwtApp</c></term><description><c>/api</c> 用户面专用（H5 / App / 第三方）</description></item>
/// </list>
/// 两套独立的 Issuer / Audience / Key：拿后台 token 调用户接口（或反过来）会因受众/签名
/// 校验失败直接 401，绝不互相兜底。
/// </summary>
public static class AuthSchemes
{
    /// <summary>管理面（/admin）：后台管理员 token</summary>
    public const string JwtAdmin = "JwtAdmin";

    /// <summary>用户面（/api）：H5 / App / 第三方用户 token（历史名称 JwtApi 已废弃）</summary>
    public const string JwtApp = "JwtApp";
}
