using FreeSql;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using SB.Framework.WebApi.Extensions;
using SB.Framework.Core.FreeSql;
using SB.Framework.Models;
using SB.Framework.Services;

namespace SB.Framework.WebApi.Controllers
{
    [ApiController, Authorize(Policy = AuthSchemes.JwtAdmin), Route("admin/backgroundtask")]
    public class BackgroundTaskController : Controller
    {
        private readonly IBackgroundTaskManager _taskManager;
        private readonly IFreeSql _fsql;

        public BackgroundTaskController(IBackgroundTaskManager taskManager, IFreeSql fsql)
        {
            _taskManager = taskManager;
            _fsql = fsql;
        }

        /// <summary>
        /// 全部后台任务及其运行状态
        /// </summary>
        [HttpGet("list")]
        public List<BackgroundTaskInfo> List()
        {
            // 恢复：机械转换曾把 Result.Success(tasks) 的数据丢掉，这里恢复返回任务清单
            return _taskManager.GetAllTasks();
        }

        /// <summary>
        /// 启动任务（纯命令，无响应体）
        /// </summary>
        [HttpPost("start")]
        public async Task Start([FromBody] TaskNameRequest request)
        {
            try
            {
                await _taskManager.StartTask(request.Name);
            }
            catch (Exception ex) { throw ApiException.BusinessRule(ex.Message); }
        }

        /// <summary>
        /// 停止任务（纯命令，无响应体）
        /// </summary>
        [HttpPost("stop")]
        public async Task Stop([FromBody] TaskNameRequest request)
        {
            try
            {
                await _taskManager.StopTask(request.Name);
            }
            catch (Exception ex) { throw ApiException.BusinessRule(ex.Message); }
        }

        /// <summary>
        /// 重启任务（纯命令，无响应体）
        /// </summary>
        [HttpPost("restart")]
        public async Task Restart([FromBody] TaskNameRequest request)
        {
            try
            {
                await _taskManager.RestartTask(request.Name);
            }
            catch (Exception ex) { throw ApiException.BusinessRule(ex.Message); }
        }

        /// <summary>
        /// 立即触发一次执行（绕过轮询间隔）
        /// </summary>
        [HttpPost("runonce")]
        public async Task RunOnce([FromBody] TaskNameRequest request)
        {
            try
            {
                var (ok, error) = await _taskManager.RunOnce(request.Name);
                if (!ok)
                    throw ApiException.BusinessRule($"任务 '{request.Name}' 执行失败: {error}");
            }
            catch (ApiException) { throw; }
            catch (Exception ex) { throw ApiException.BusinessRule(ex.Message); }
        }

        /// <summary>
        /// 某个任务的近期执行日志
        /// </summary>
        [HttpGet("getlogs")]
        public List<BackgroundTaskLog> GetLogs(string name, int limit = 100)
        {
            var logs = _fsql.Select<BackgroundTaskLog>()
                .Where(l => l.TaskName == name)
                .OrderByDescending(l => l.CreatedTime)
                .Take(limit)
                .ToList();
            // 恢复：机械转换曾把 Result.Success(logs) 的数据丢掉
            return logs;
        }

        /// <summary>
        /// 系统日志分页查询
        /// </summary>
        [HttpGet("loglist")]
        public PagedResult<BackgroundTaskLog> LogList(LogSource? source = null, string? taskName = null,
            TaskLogLevel? logLevel = null, int page = 1, int pageSize = 20)
        {
            var query = _fsql.Select<BackgroundTaskLog>();
            query = query.WhereIf(source.HasValue, l => l.Source == source!.Value);
            query = query.WhereIf(!string.IsNullOrEmpty(taskName), l => l.TaskName == taskName);
            query = query.WhereIf(logLevel.HasValue, l => l.LogLevel == logLevel!.Value);
            query = query.OrderByDescending(l => l.CreatedTime);

            var logs = query.Count(out long dataCount).Page(page, pageSize).ToList();
            return PagedResult<BackgroundTaskLog>.From(logs, dataCount, page, pageSize);
        }

        /// <summary>
        /// 重新加载任务参数（纯命令，无响应体）
        /// </summary>
        [HttpPost("reloadparameters")]
        public async Task ReloadParameters([FromBody] TaskNameRequest request)
        {
            try
            {
                await _taskManager.ReloadParameters(request.Name);
            }
            catch (Exception ex) { throw ApiException.BusinessRule(ex.Message); }
        }

        /// <summary>任务操作（启停 / 手动执行 / 重载参数）的请求体</summary>
        public sealed record TaskNameRequest
        {
            /// <summary>任务名</summary>
            public string Name { get; set; } = "";
        }
    }
}
