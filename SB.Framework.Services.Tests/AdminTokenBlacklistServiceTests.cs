using FreeSql;
using Microsoft.Extensions.Logging;
using SB.Framework.Models;
using SB.Framework.Services;
using Xunit;
using FluentAssertions;

namespace SB.Framework.Services.Tests;

/// <summary>
/// AdminTokenBlacklistService 单元测试（SQLite 内存库 + 内存缓存，不依赖外部服务）。
/// 覆盖：Add 后 IsBlacklisted 为 true；未加入的 token 为 false；重复 Add 幂等；hash 正确性。
/// </summary>
public class AdminTokenBlacklistServiceTests : IDisposable
{
    private readonly IFreeSql _fsql;
    private readonly AdminTokenBlacklistService _service;
    private readonly InMemoryCacheService _cache;

    public AdminTokenBlacklistServiceTests()
    {
        // 初始化 SQLitePCL（bundle 包需要显式 Init）
        SQLitePCL.Batteries.Init();

        // SQLite 内存库：每个测试实例独立，互不干扰
        _fsql = new FreeSqlBuilder()
            .UseConnectionString(DataType.Sqlite, "Data Source=:memory:")
            .Build();
        _fsql.CodeFirst.SyncStructure<AdminTokenBlacklist>();

        _cache = new InMemoryCacheService();
        _service = new AdminTokenBlacklistService(_fsql, _cache,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AdminTokenBlacklistService>.Instance);
    }

    public void Dispose() => _fsql.Dispose();

    [Fact]
    public void ComputeTokenHash_SameToken_SameHash()
    {
        var token = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abc123";
        var h1 = AdminTokenBlacklistService.ComputeTokenHash(token);
        var h2 = AdminTokenBlacklistService.ComputeTokenHash(token);

        h1.Should().Be(h2);
        h1.Length.Should().Be(64); // SHA256 hex = 64 字符
        h1.Should().MatchRegex("^[0-9a-f]{64}$"); // 小写十六进制
    }

    [Fact]
    public void ComputeTokenHash_DifferentToken_DifferentHash()
    {
        var h1 = AdminTokenBlacklistService.ComputeTokenHash("token-a");
        var h2 = AdminTokenBlacklistService.ComputeTokenHash("token-b");

        h1.Should().NotBe(h2);
    }

    [Fact]
    public async Task AddAsync_Then_IsBlacklisted_ReturnsTrue()
    {
        var token = "admin-token-12345";
        var expiresAt = DateTime.UtcNow.AddHours(1);

        await _service.AddAsync(token, expiresAt);

        var result = await _service.IsBlacklistedAsync(token);
        result.Should().BeTrue();
    }

    [Fact]
    public async Task IsBlacklisted_NotAdded_ReturnsFalse()
    {
        var token = "never-added-token";

        var result = await _service.IsBlacklistedAsync(token);
        result.Should().BeFalse();
    }

    [Fact]
    public async Task AddAsync_DuplicateToken_Idempotent()
    {
        var token = "duplicate-token";
        var expiresAt = DateTime.UtcNow.AddHours(1);

        // 第一次添加
        await _service.AddAsync(token, expiresAt);
        // 第二次添加（相同 token）—— 应幂等，不报错
        await _service.AddAsync(token, expiresAt);

        var result = await _service.IsBlacklistedAsync(token);
        result.Should().BeTrue();

        // 验证只有一条记录
        var count = await _fsql.Select<AdminTokenBlacklist>()
            .Where(b => b.TokenHash == AdminTokenBlacklistService.ComputeTokenHash(token))
            .CountAsync();
        count.Should().Be(1);
    }

    [Fact]
    public async Task AddAsync_EmptyToken_DoesNotThrow()
    {
        var act = async () => await _service.AddAsync("", DateTime.UtcNow);
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task IsBlacklisted_EmptyToken_ReturnsFalse()
    {
        var result = await _service.IsBlacklistedAsync("");
        result.Should().BeFalse();
    }

    [Fact]
    public async Task AddAsync_StoredHashIsCorrect()
    {
        var token = "test-token-for-hash";
        var expiresAt = DateTime.UtcNow.AddHours(2);
        var expectedHash = AdminTokenBlacklistService.ComputeTokenHash(token);

        await _service.AddAsync(token, expiresAt);

        var row = await _fsql.Select<AdminTokenBlacklist>()
            .Where(b => b.TokenHash == expectedHash).FirstAsync();
        row.Should().NotBeNull();
        row!.TokenHash.Should().Be(expectedHash);
        row.ExpiresAt.Should().Be(expiresAt);
    }

    [Fact]
    public async Task AddAsync_ThenCachePopulated()
    {
        var token = "cache-test-token";
        var expiresAt = DateTime.UtcNow.AddHours(1);

        await _service.AddAsync(token, expiresAt);
        await _service.IsBlacklistedAsync(token); // 触发缓存回填

        var hash = AdminTokenBlacklistService.ComputeTokenHash(token);
        var cached = _cache.Get<bool>($"admin_token_bl:{hash}");
        cached.Should().BeTrue();
    }

    [Fact]
    public async Task CleanupExpiredAsync_RemovesExpiredRows()
    {
        var token1 = "expired-token";
        var token2 = "valid-token";
        var past = DateTime.UtcNow.AddHours(-1);
        var future = DateTime.UtcNow.AddHours(1);

        await _service.AddAsync(token1, past);
        await _service.AddAsync(token2, future);

        var deleted = await _service.CleanupExpiredAsync();

        deleted.Should().Be(1);
        (await _service.IsBlacklistedAsync(token1)).Should().BeFalse();
        (await _service.IsBlacklistedAsync(token2)).Should().BeTrue();
    }
}

/// <summary>
/// 内存缓存实现（测试用）—— 模拟 ICacheService 行为，不依赖外部 Redis/MemoryCache。
/// </summary>
internal class InMemoryCacheService : ICacheService
{
    private readonly Dictionary<string, (object Value, DateTime ExpiresAt)> _store = new();
    private readonly object _lock = new();

    public string ProviderName => "InMemoryTest";

    public T Get<T>(string key)
    {
        lock (_lock)
        {
            if (!_store.TryGetValue(key, out var entry)) return default!;
            if (entry.ExpiresAt < DateTime.UtcNow)
            {
                _store.Remove(key);
                return default!;
            }
            return entry.Value is T result ? result : default!;
        }
    }

    public void Set<T>(string key, T value, TimeSpan? expiration = null)
    {
        lock (_lock)
        {
            var expires = expiration.HasValue
                ? DateTime.UtcNow.Add(expiration.Value)
                : DateTime.UtcNow.AddHours(1);
            _store[key] = (value!, expires);
        }
    }

    public void Remove(string key)
    {
        lock (_lock) { _store.Remove(key); }
    }

    public void RemoveByPrefix(string keyPrefix)
    {
        lock (_lock)
        {
            var keys = _store.Keys.Where(k => k.StartsWith(keyPrefix)).ToList();
            foreach (var k in keys) _store.Remove(k);
        }
    }

    public void ClearAll()
    {
        lock (_lock) { _store.Clear(); }
    }
}
