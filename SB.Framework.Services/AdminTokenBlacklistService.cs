using System.Security.Cryptography;
using System.Text;
using FreeSql;
using Microsoft.Extensions.Logging;
using SB.Framework.Core.Attribute;
using SB.Framework.Core.Util;
using SB.Framework.Models;

namespace SB.Framework.Services;

/// <summary>
/// 管理员 token 黑名单服务 —— 「退出登录即失效」的核心实现。
///
/// 设计：<b>DB 为主存储</b>（重启不丢、多实例一致），<see cref="ICacheService"/> 只做加速层。
/// <list type="bullet">
/// <item>写入（登出）：<c>AddAsync</c> 先查库去重（存在即返回），再插入；DB 失败向上抛，
///   绝不返回成功但黑名单没写上。</item>
/// <item>读取（鉴权）：<c>IsBlacklistedAsync</c> 先查缓存，miss 查库；命中回填缓存
///   （TTL = ExpiresAt - now，最少 1 分钟）；缓存异常 catch 后降级查库，不影响鉴权。</item>
/// <item>缓存禁用（CacheNullService）时 Get 返回 default、Set 是 no-op —— 功能退化为
///   每次查库，正确性不受影响。</item>
/// </list>
///
/// 只存 <b>SHA256(token) 摘要</b>，不存明文 token：数据库泄露时不直接暴露可用凭据。
/// </summary>
[AutoDependencyInjection]
public class AdminTokenBlacklistService
{
    /// <summary>缓存 key 前缀（后接 token hash）</summary>
    private const string CacheKeyPrefix = "admin_token_bl:";

    private readonly IFreeSql _fsql;
    private readonly ICacheService _cache;
    private readonly ILogger<AdminTokenBlacklistService> _logger;

    public AdminTokenBlacklistService(IFreeSql fsql, ICacheService cache,
        ILogger<AdminTokenBlacklistService> logger)
    {
        _fsql = fsql;
        _cache = cache;
        _logger = logger;
    }

    /// <summary>
    /// 计算 token 的 SHA256 十六进制摘要（小写）。同一 token 结果稳定一致。
    /// </summary>
    public static string ComputeTokenHash(string token)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>
    /// 登出时把 token 摘要写入黑名单。
    /// <b>DB 失败向上抛</b>（不能让登出返回成功但黑名单没写上）；重复写入幂等（已存在则跳过）。
    /// </summary>
    /// <param name="token">原始 token（仅用于算摘要，不落库）</param>
    /// <param name="expiresAt">该 token 的过期时间（UTC），用于清理与缓存 TTL 对齐</param>
    public async Task AddAsync(string token, DateTime expiresAt)
    {
        if (string.IsNullOrWhiteSpace(token)) return;

        var hash = ComputeTokenHash(token);

        // 幂等：已存在（含过期记录）则不重复写。唯一索引兜底并发重复，先查避免无谓插入报错。
        var exists = await _fsql.Select<AdminTokenBlacklist>()
            .Where(b => b.TokenHash == hash).AnyAsync();
        if (exists) return;

        await _fsql.Insert(new AdminTokenBlacklist
        {
            TokenHash = hash,
            ExpiresAt = expiresAt,
            CreatedTime = AppTime.UtcNow,
        }).ExecuteAffrowsAsync();

        // 写入成功 → 立即让缓存失效，防止「鉴权缓存里还是未命中」的窗口期
        CacheRemove(hash);
    }

    /// <summary>
    /// 判断 token 是否已被拉黑（登出过）。
    /// 缓存命中即返回；miss 查库并回填；缓存异常降级查库。
    /// </summary>
    public async Task<bool> IsBlacklistedAsync(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;

        var hash = ComputeTokenHash(token);

        // ① 缓存加速层：异常不得影响鉴权，降级查库
        try
        {
            if (_cache.Get<bool>(CacheKey(hash))) return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "读取黑名单缓存失败，降级查库 hash={Hash}", hash[..8]);
        }

        // ② DB 主存储
        var row = await _fsql.Select<AdminTokenBlacklist>()
            .Where(b => b.TokenHash == hash).FirstAsync();
        if (row == null) return false;

        // ③ 回填缓存（TTL = ExpiresAt - now，最少 1 分钟；过期记录也缓存，防重复查库）
        CacheSet(CacheKey(hash), row.ExpiresAt);
        return true;
    }

    /// <summary>
    /// 清理已过期的黑名单记录（token 过期后本就无效，记录可删）。
    /// 供后台任务定期调用；当前无自动任务，手动/计划触发均可。
    /// </summary>
    /// <returns>删除的行数</returns>
    public async Task<int> CleanupExpiredAsync(DateTime? utcNow = null)
    {
        var now = utcNow ?? AppTime.UtcNow;

        var affected = await _fsql.Delete<AdminTokenBlacklist>()
            .Where(b => b.ExpiresAt <= now).ExecuteAffrowsAsync();

        // 过期记录的缓存 TTL 早已到期，无需逐个清理（避免 N 次 Redis 调用）
        if (affected > 0)
            _logger.LogInformation("清理过期黑名单记录 {Count} 条", affected);
        return affected;
    }

    private static string CacheKey(string hash) => CacheKeyPrefix + hash;

    private void CacheSet(string key, DateTime expiresAt)
    {
        try
        {
            // TTL 与 token 剩余有效期对齐（最少 1 分钟）：过期后缓存自动失效，
            // 下次查库时记录可能已被 CleanupExpired 删除 → 返回 false，正确。
            var ttl = expiresAt - AppTime.UtcNow;
            if (ttl < TimeSpan.FromMinutes(1)) ttl = TimeSpan.FromMinutes(1);
            _cache.Set(key, true, ttl);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "写入黑名单缓存失败（不影响功能）key={Key}", key);
        }
    }

    private void CacheRemove(string hash)
    {
        try { _cache.Remove(CacheKey(hash)); }
        catch (Exception ex) { _logger.LogWarning(ex, "删除黑名单缓存失败 hash={Hash}", hash[..8]); }
    }
}
