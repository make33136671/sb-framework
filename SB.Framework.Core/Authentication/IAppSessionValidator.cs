using Microsoft.AspNetCore.Http;
using System.Security.Claims;

namespace SB.Framework.Core.Authentication;

/// <summary>
/// 用户面（/api，<c>JwtApp</c>）会话校验钩子 —— 「单点登录 + 在线踢人」的执行点
/// （docs/API_REDESIGN_PLAN.md §3.5.6）。
///
/// 放在 Core 是为了让 <c>SB.Framework.WebApi</c>（JwtSetup 里调用本接口）与
/// <c>SB.Framework.Services</c>（具体实现）之间保持单向依赖：Core ← WebApi ← Services。
///
/// 默认注册空实现（永远通过）；业务层注册 <c>AppSessionValidationService</c> 覆盖。
/// </summary>
public interface IAppSessionValidator
{
    /// <summary>校验本次请求的 token 是否为该账号的当前有效会话</summary>
    Task<(bool Ok, string? Reason)> ValidateAsync(HttpContext http, ClaimsPrincipal principal);
}

/// <summary>默认空实现：未接入会话系统时永远通过。</summary>
public sealed class NoopAppSessionValidator : IAppSessionValidator
{
    public Task<(bool Ok, string? Reason)> ValidateAsync(HttpContext http, ClaimsPrincipal principal)
        => Task.FromResult((true, (string?)null));
}
