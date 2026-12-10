using SB.Framework.Models;

namespace SB.Framework.Core.Authentication;

/// <summary>
/// 用户面（/api，<c>JwtApp</c>）token 签发入口 —— <b>所有</b> /api 登录点都必须走这里，
/// 保证 jti / TokenVersion / 会话表三者一致（docs/API_REDESIGN_PLAN.md §3.5）。
///
/// 为什么必须集中：
/// <list type="bullet">
///   <item>token 必须带 <c>jti</c>，会话表靠它判定「是不是当前有效会话」（单点登录）；</item>
///   <item>token 必须带 <c>TokenVersion</c>，账号级硬失效靠它生效；</item>
///   <item>登录成功必须写会话表，否则第二个请求就会被 <see cref="IAppSessionValidator"/> 拒掉。</item>
/// </list>
/// 历史上 <c>ApiAuthService</c> 在「登录」「注册」两处各拼一次 claims 并直接
/// <c>CreateToken</c>，没有 jti / 会话 —— 这正是「新登录顶不掉旧登录」的根因。
///
/// 实现位于 <c>SB.Framework.WebApi</c>（<c>AppTokenIssuer</c>），由 DI 注册。
/// </summary>
public interface IAppTokenIssuer
{
    /// <summary>
    /// 为已登录用户签发 /api token <b>并</b>建立会话（同账号旧会话自动被顶掉）。
    /// </summary>
    /// <param name="member">登录成功的会员</param>
    /// <param name="extraClaims">附加 claim（Id/Username/jti/TokenVersion 由实现自动添加，勿重复）</param>
    Task<(string AccessToken, DateTime ExpiresAt)> IssueAsync(
        Member member, IEnumerable<System.Security.Claims.Claim>? extraClaims = null);
}
