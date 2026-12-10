using Microsoft.Extensions.Logging;
using SB.Framework.Core.Attribute;
using SB.Framework.Core.Util;
using SB.Framework.Models;

namespace SB.Framework.Services;

/// <summary>
/// 用户面会话存储（docs/API_REDESIGN_PLAN.md §3.5）。
///
/// <b>DB (FreeSql) 是主存储</b>，<see cref="ICacheService"/> 只做加速层：
/// <list type="bullet">
/// <item>读取：缓存命中即不查库；miss 才回查 DB 并回填 <b>（TTL = token 剩余有效期）</b>。</item>
/// <item>踢人：<b>先写 DB（RevokedAt + 清 Jti + TokenVersion++）→ 再删缓存</b>。绝不能只删缓存，
///   否则 Redis 重启或进程重启后，被踢的人又活了。</item>
/// <item>在线判定：<see cref="AppLoginSession.LastSeenAt"/> 超过 <see cref="OfflineAfter"/> 视为离线。</item>
/// </list>
///
/// 缓存不可用（CacheNullService）时退化为每次查库 —— 功能正确，只是慢一点，绝不因此失效。
/// </summary>
[AutoDependencyInjection]
public class AppSessionService
{
    /// <summary>LastSeenAt 节流写入间隔（避免每请求写库）</summary>
    private static readonly TimeSpan TouchInterval = TimeSpan.FromSeconds(60);

    /// <summary>超过该时长没有活动视为离线（在线列表展示用）</summary>
    public static readonly TimeSpan OfflineAfter = TimeSpan.FromMinutes(5);

    private readonly IFreeSql _fsql;
    private readonly ICacheService _cache;
    private readonly ILogger<AppSessionService> _logger;

    public AppSessionService(IFreeSql fsql, ICacheService cache, ILogger<AppSessionService> logger)
    {
        _fsql = fsql;
        _cache = cache;
        _logger = logger;
    }

    private static string CacheKey(int memberId) => $"app_session:{memberId}";

    /// <summary>会话快照（放入缓存的对象，字段精简、可 JSON 序列化）</summary>
    public sealed record SessionSnapshot(int MemberId, string Jti, int TokenVersion, DateTime ExpiresAt, DateTime? RevokedAt);

    /// <summary>
    /// 读取该会员当前会话。缓存 miss 时回查 DB 并回填（TTL = token 剩余有效期，最少 1 分钟）。
    /// </summary>
    public async Task<SessionSnapshot?> GetAsync(int memberId)
    {
        var key = CacheKey(memberId);
        try
        {
            var cached = _cache.Get<SessionSnapshot>(key);
            if (cached != null) return cached;
        }
        catch (Exception ex)
        {
            // 缓存故障不得影响鉴权：降级为查库
            _logger.LogWarning(ex, "读取会话缓存失败，降级查库 memberId={MemberId}", memberId);
        }

        var row = await _fsql.Select<AppLoginSession>().Where(s => s.MemberId == memberId).FirstAsync();
        if (row == null) return null;

        var snapshot = new SessionSnapshot(row.MemberId, row.Jti, row.TokenVersion, row.ExpiresAt, row.RevokedAt);
        CacheSet(key, snapshot, row.ExpiresAt);
        return snapshot;
    }

    /// <summary>读取完整会话行（后台「在线会话」展示用）</summary>
    public async Task<AppLoginSession?> GetDetailAsync(int memberId)
        => await _fsql.Select<AppLoginSession>().Where(s => s.MemberId == memberId).FirstAsync();

    private void CacheSet(string key, SessionSnapshot snapshot, DateTime expiresAt)
    {
        try
        {
            // TTL 必须 = token 剩余有效期：修掉旧实现「IMemoryCache 永不淘汰」的泄漏
            var ttl = expiresAt - AppTime.UtcNow;
            if (ttl < TimeSpan.FromMinutes(1)) ttl = TimeSpan.FromMinutes(1);
            _cache.Set(key, snapshot, ttl);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "写入会话缓存失败（不影响功能）key={Key}", key);
        }
    }

    private void CacheRemove(int memberId)
    {
        try { _cache.Remove(CacheKey(memberId)); }
        catch (Exception ex) { _logger.LogWarning(ex, "删除会话缓存失败 memberId={MemberId}", memberId); }
    }

    /// <summary>
    /// 登录成功：建立/顶掉该账号的会话（方案①单点登录 —— 新登录即顶掉旧登录）。
    /// </summary>
    /// <param name="memberId">会员 id</param>
    /// <param name="jti">本次 token 的 jti</param>
    /// <param name="tokenVersion">签发时写入的 TokenVersion</param>
    /// <param name="expiresAt">token 过期时间（UTC）</param>
    /// <param name="ip">客户端 IP</param>
    /// <param name="userAgent">User-Agent</param>
    public async Task UpsertLoginAsync(int memberId, string jti, int tokenVersion, DateTime expiresAt,
        string? ip, string? userAgent)
    {
        var now = AppTime.UtcNow;
        var existing = await _fsql.Select<AppLoginSession>().Where(s => s.MemberId == memberId).FirstAsync();

        if (existing == null)
        {
            await _fsql.Insert(new AppLoginSession
            {
                MemberId = memberId,
                Jti = jti,
                TokenVersion = tokenVersion,
                Ip = ip ?? "",
                UserAgent = Truncate(userAgent, 512),
                CreatedAt = now,
                LastSeenAt = now,
                ExpiresAt = expiresAt,
                RevokedAt = null,
                RevokeReason = null,
                RevokedBy = null,
            }).ExecuteAffrowsAsync();
        }
        else
        {
            // 已有会话 → 覆盖（旧会话自动失效 = 被新登录顶掉）
            existing.Jti = jti;
            existing.TokenVersion = tokenVersion;
            existing.Ip = ip ?? "";
            existing.UserAgent = Truncate(userAgent, 512);
            existing.CreatedAt = now;
            existing.LastSeenAt = now;
            existing.ExpiresAt = expiresAt;
            existing.RevokedAt = null;
            existing.RevokeReason = null;
            existing.RevokedBy = null;
            await _fsql.Update<AppLoginSession>().SetSource(existing).ExecuteAffrowsAsync();
        }

        // DB 写完再删缓存：保证「先持久化、后失效加速层」
        CacheRemove(memberId);
    }

    /// <summary>
    /// 踢下线：<b>先写 DB</b>（RevokedAt + 清 Jti）→ <b>再删缓存</b>。
    /// 同时 <c>Member.TokenVersion++</c> 做账号级硬失效兜底。
    /// </summary>
    /// <param name="memberId">会员 id</param>
    /// <param name="reason">吊销原因，见 <see cref="SessionRevokeReason"/></param>
    /// <param name="operatorName">操作人（审计：谁在什么时候踢了哪个用户）</param>
    /// <returns>是否确实吊销了一条有效会话</returns>
    public async Task<bool> RevokeAsync(int memberId, string reason, string? operatorName = null)
    {
        var now = AppTime.UtcNow;

        var affected = 0;
        var existing = await _fsql.Select<AppLoginSession>().Where(s => s.MemberId == memberId).FirstAsync();
        if (existing != null)
        {
            existing.RevokedAt = now;
            existing.RevokeReason = reason;
            existing.RevokedBy = Truncate(operatorName, 64);
            existing.Jti = "";
            affected = await _fsql.Update<AppLoginSession>().SetSource(existing).ExecuteAffrowsAsync();

            _logger.LogWarning("会话已吊销 memberId={MemberId} reason={Reason} by={Operator}",
                memberId, reason, operatorName ?? "(system)");
        }

        // 账号级硬失效：即使会话表被误清，旧 token 也会因版本号不匹配而失效
        await BumpTokenVersionAsync(memberId);

        // DB 全部写完，最后才删缓存
        CacheRemove(memberId);
        return affected > 0;
    }

    /// <summary>账号级硬失效：<c>Member.TokenVersion++</c>，所有已签发 token 立即失效。</summary>
    public async Task BumpTokenVersionAsync(int memberId)
    {
        await _fsql.Update<Member>()
            .Where(m => m.Id == memberId)
            .SetRaw("TokenVersion = TokenVersion + 1")
            .ExecuteAffrowsAsync();
        CacheRemove(memberId);
    }

    /// <summary>
    /// 活跃时间节流更新（默认 60s 一次），用于「在线」判定。
    /// 只更新 DB 的 LastSeenAt，不动缓存。
    /// </summary>
    public async Task TouchAsync(int memberId)
    {
        var threshold = AppTime.UtcNow - TouchInterval;
        await _fsql.Update<AppLoginSession>()
            .Where(s => s.MemberId == memberId && s.LastSeenAt < threshold)
            .SetRaw("LastSeenAt = now()")
            .ExecuteAffrowsAsync();
    }

    /// <summary>
    /// 在线状态：有未吊销且未过期、且最近 <see cref="OfflineAfter"/> 内有活动的会话。
    /// </summary>
    public static bool IsOnline(AppLoginSession session)
        => session.RevokedAt is null
           && session.ExpiresAt > AppTime.UtcNow
           && session.LastSeenAt > AppTime.UtcNow - OfflineAfter;

    private static string? Truncate(string? s, int max)
        => s == null ? null : (s.Length <= max ? s : s[..max]);
}
