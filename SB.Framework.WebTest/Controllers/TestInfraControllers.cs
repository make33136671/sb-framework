using FreeSql;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SB.Framework.Models;
using SB.Framework.Services;

namespace SB.Framework.WebTest.Controllers;

/// <summary>
/// 缓存场景:直接驱动 ICacheService 全部方法
/// (Provider 由 appsettings CacheConfig 决定:Memory / Redis / 关闭)。
/// </summary>
[ApiController, Route("/test/cache/[action]")]
public class TestCacheController : ControllerBase
{
    private readonly ICacheService _cache;

    public TestCacheController(ICacheService cache) => _cache = cache;

    /// <summary>当前缓存 Provider(Memory/Redis/Null)</summary>
    [HttpGet, AllowAnonymous]
    public object Provider() => new { Provider = _cache.ProviderName };

    /// <summary>Set + Get(对象往返序列化)</summary>
    [HttpPost, AllowAnonymous]
    public object Set([FromBody] CacheSetRequest request)
    {
        _cache.Set(request.Key, new { Value = request.Value, WrittenAt = SB.Framework.Core.Util.AppTime.Now },
            TimeSpan.FromSeconds(request.ExpireSeconds));
        return new { Key = request.Key, ReadBack = _cache.Get<object>(request.Key) };
    }

    /// <summary>Get(不存在返回默认值)</summary>
    [HttpGet, AllowAnonymous]
    public object Get([FromQuery] string key)
    {
        var v = _cache.Get<object>(key);
        if (v == null) throw ApiException.BusinessRule($"'{key}' 不存在或已过期");
        return new { Key = key, Value = v };
    }

    /// <summary>精确 Remove</summary>
    [HttpPost, AllowAnonymous]
    public object Remove([FromBody] CacheKeyRequest request)
    {
        var key = request.Key;
        _cache.Remove(key);
        return new { Key = key, Removed = true, ReadBackIsNull = _cache.Get<object>(key) == null };
    }

    /// <summary>按前缀批量移除</summary>
    [HttpPost, AllowAnonymous]
    public object RemoveByPrefix([FromBody] CachePrefixRequest request)
    {
        _cache.RemoveByPrefix(request.Prefix);
        return new { RemovedPrefix = request.Prefix };
    }

    /// <summary>前缀计数(Provider 支持时)</summary>
    [HttpGet, AllowAnonymous]
    public object CountByPrefix([FromQuery] string prefix)
        => new { Prefix = prefix, Count = _cache.CountByPrefix(prefix) };

    /// <summary>写入缓存请求体</summary>
    public sealed record CacheSetRequest
    {
        /// <summary>缓存键</summary>
        public string Key { get; set; } = "";
        /// <summary>缓存值</summary>
        public string Value { get; set; } = "";
        /// <summary>过期秒数(默认 60)</summary>
        public int ExpireSeconds { get; set; } = 60;
    }

    /// <summary>单键操作请求体</summary>
    public sealed record CacheKeyRequest
    {
        /// <summary>缓存键</summary>
        public string Key { get; set; } = "";
    }

    /// <summary>按前缀批量操作请求体</summary>
    public sealed record CachePrefixRequest
    {
        /// <summary>缓存键前缀</summary>
        public string Prefix { get; set; } = "";
    }
}

/// <summary>
/// 后台任务场景:列出任务 / 手动触发 / 查看任务日志。
/// 任务本体 OrderTimeoutTask 由 WebTestTaskRegistration 注册(演示衍生项目接入姿势)。
/// </summary>
[ApiController, Route("/test/task/[action]")]
public class TestTaskController : ControllerBase
{
    private readonly IBackgroundTaskManager _manager;

    public TestTaskController(IBackgroundTaskManager manager) => _manager = manager;

    /// <summary>全部任务(含框架内置 DatabaseBackup 与 WebTest 的 OrderTimeout)</summary>
    [HttpGet, AllowAnonymous]
    public object Tasks() => _manager.GetAllTasks().Select(t => new
    {
        t.Name,
        t.DisplayName,
        Status = t.Status.ToString(),
        NextRunTime = t.NextRunTime,
        RecentRuns = t.ExecutionRecords.TakeLast(3).Select(r => new
        {
            r.StartTime,
            r.Success,
            r.ErrorMessage,
        }).ToList(),
    }).ToList();

    /// <summary>手动触发一次(绕过 Interval,验证任务体 + 熔断路径)</summary>
    [HttpPost, AllowAnonymous]
    public async Task<object> RunOnce([FromBody] TaskNameRequest request)
    {
        var name = request.Name;
        var (ok, error) = await _manager.RunOnce(name);
        if (!ok) throw ApiException.BusinessRule($"{name} 执行失败: {error}");
        return new { Task = name, Executed = true };
    }

    /// <summary>启动任务(进入框架轮询调度)</summary>
    [HttpPost, AllowAnonymous]
    public async Task<object> Start([FromBody] TaskNameRequest request)
    {
        var name = request.Name;
        await _manager.StartTask(name);
        return new { Task = name, Status = _manager.GetTaskStatus(name).ToString() };
    }

    /// <summary>停止任务</summary>
    [HttpPost, AllowAnonymous]
    public async Task<object> Stop([FromBody] TaskNameRequest request)
    {
        var name = request.Name;
        await _manager.StopTask(name);
        return new { Task = name, Status = _manager.GetTaskStatus(name).ToString() };
    }

    /// <summary>任务日志(SYS_BackgroundTaskLog,验证 WriteTaskLog 落库)</summary>
    [HttpGet, AllowAnonymous]
    public PagedResult<BackgroundTaskLog> Logs([FromQuery] int pageSize = 20)
    {
        var fsql = (IFreeSql)HttpContext.RequestServices.GetService(typeof(IFreeSql))!;
        var logs = fsql.Select<BackgroundTaskLog>()
            .Where(l => l.TaskName == "OrderTimeout")
            .OrderByDescending(l => l.Id)
            .Take(pageSize)
            .ToList();
        return PagedResult<BackgroundTaskLog>.From(logs, logs.Count, 1, pageSize);
    }

    /// <summary>任务名请求体</summary>
    public sealed record TaskNameRequest
    {
        /// <summary>任务名(如 OrderTimeout)</summary>
        public string Name { get; set; } = "";
    }
}
