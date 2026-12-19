using FreeSql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SB.Framework.Core.BackgroundTask;
using SB.Framework.Core.Util;
using SB.Framework.Models;

namespace SB.Framework.Services.BackgroundTasks
{
    /// <summary>
    /// 数据库自动备份任务
    ///
    /// <para><b>职责划分（2026-12 重构）</b></para>
    /// <list type="bullet">
    ///   <item>定时器 / 节流：本任务的 Interval 轮询 + <see cref="ShouldRunNowAsync"/> 只判断"距上次备份是否已满
    ///   backup_interval_hours"，<b>不判断业务开关</b>。到点就调用 <see cref="ExecuteTaskAsync"/>。</item>
    ///   <item>业务开关：由被执行的备份逻辑自己判断（本类 <see cref="ExecuteTaskAsync"/> 与
    ///   <see cref="DatabaseBackupService.BackupAndUploadAsync"/> 内双重判断），关闭则跳过、不发 ERROR。</item>
    /// </list>
    /// <para>
    /// 之所以不再把"开关"塞进 ShouldRunNowAsync：那样定时器一跳过，任务内部的开关检查就永远没有机会执行，
    /// 两个职责耦合在一起，会出现"开关关着却在备份 / 关着却刷失败日志"这类无法解释的现象。
    /// </para>
    /// </summary>
    public class DatabaseBackupTask : BaseBackgroundTask
    {
        private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);
        private readonly IServiceScopeFactory _scopeFactory;

        public DatabaseBackupTask(
            ILogger<DatabaseBackupTask> logger,
            IFreeSql fsql,
            IServiceScopeFactory scopeFactory)
            : base(logger, fsql)
        {
            _scopeFactory = scopeFactory;
        }

        public override string DisplayName => "数据库自动备份";

        protected override TimeSpan Interval => PollInterval;

        /// <summary>
        /// 下次执行时间 = 上次本地备份时间 + backup_interval_hours。
        /// 只反映"调度时间"：总开关关闭时仍返回调度时间（任务本身在跑，只是每轮都会自行跳过），
        /// 便于管理后台区分"任务停了"和"任务在跑但备份被关"。
        /// </summary>
        public override DateTime? NextRunTime
        {
            get
            {
                if (Status != SB.Framework.Core.BackgroundTask.TaskStatus.Running) return null;
                using var scope = _scopeFactory.CreateScope();
                var fsql = scope.ServiceProvider.GetRequiredService<IFreeSql>();
                return ComputeNextRunTime(fsql);
            }
        }

        /// <summary>
        /// 节流条件（<b>只做调度节流</b>）：
        ///   - backup_interval_hours &lt;= 0 → 视为"不定时备份"，本轮跳过；
        ///   - 距上次备份不足 interval 小时 → 本轮跳过。
        /// 业务总开关 backup_auto_enabled <b>不在这里判断</b>，交给 <see cref="ExecuteTaskAsync"/>，
        /// 这样手动 RunOnce 与定时触发走同一条业务判断路径。
        /// 手动 RunOnceAsync 绕过此判断 → 立即进入备份流程（备份内部仍会看总开关）。
        /// </summary>
        protected override Task<bool> ShouldRunNowAsync(CancellationToken cancellationToken)
        {
            using var scope = _scopeFactory.CreateScope();
            var fsql = scope.ServiceProvider.GetRequiredService<IFreeSql>();

            var intervalHours = GetSettingInt(fsql, "backup_interval_hours", 12);
            if (intervalHours <= 0) return Task.FromResult(false); // 不定时备份

            var latest = fsql.Select<DatabaseBackup>()
                .OrderByDescending(c => c.CreatedTime)
                .First();
            if (latest != null)
            {
                var elapsedHours = (AppTime.UtcNow - normaliseUtc(latest.CreatedTime)).TotalHours;
                if (elapsedHours < intervalHours) return Task.FromResult(false);
            }
            return Task.FromResult(true);
        }

        /// <summary>
        /// 真正执行备份。这里<b>就是备份自己的业务判断入口</b>：
        ///   1. backup_auto_enabled 关闭 → 记一条 INFO「已关闭，跳过」后 return（不算失败、不进熔断）；
        ///   2. 否则调用 DatabaseBackupService.BackupAndUploadAsync（其内部会再判一次开关，防止其他入口漏判）。
        /// </summary>
        protected override async Task ExecuteTaskAsync(CancellationToken cancellationToken)
        {
            using var scope = _scopeFactory.CreateScope();
            var backupService = scope.ServiceProvider.GetRequiredService<DatabaseBackupService>();

            // 业务总开关：关闭时静默跳过。写 INFO 而不是 ERROR —— 这是"按配置不执行"，不是故障。
            // 轮询周期是 1 分钟，所以只有在状态变化时打印一次，避免每分钟刷屏。
            if (!backupService.IsAutoBackupEnabled())
            {
                LogAutoBackupSkipped(backupService);
                return;
            }

            // 完全复用 DatabaseBackupService.BackupAndUploadAsync —— 跟 admin 手动备份 / 访问令牌 API 走同一套。
            // 新契约：成功返回数据对象、业务失败直接 throw ApiException（不再有 Result.Code/Message 信封），
            // 定时任务只需把异常记成 Error 级任务日志，不再静默吞掉。
            try
            {
                var result = await backupService.BackupAndUploadAsync("auto-task", cancellationToken);

                // 开关竞态：服务层判定为关闭并返回 { skipped: true }，同样按"跳过"处理
                if (result is IReadOnlyDictionary<string, object?> d
                    && d.TryGetValue("skipped", out var skipped) && skipped is true)
                {
                    LogAutoBackupSkipped(backupService);
                }
                else
                {
                    WriteTaskLog(SB.Framework.Core.BackgroundTask.TaskLogLevel.Info, "本地备份 + 云端上传 + 清理 已执行");
                }
            }
            catch (Exception ex)
            {
                LogError($"自动备份失败: {ex.Message}");
                WriteTaskLog(SB.Framework.Core.BackgroundTask.TaskLogLevel.Error, $"自动备份失败: {ex.Message}");
            }
        }

        /// <summary>开关关闭时的日志：状态变化才写，避免 1 分钟轮询把同一句刷满日志表</summary>
        private bool _lastAutoBackupDisabled;
        private void LogAutoBackupSkipped(DatabaseBackupService backupService)
        {
            if (_lastAutoBackupDisabled) return;
            _lastAutoBackupDisabled = true;
            LogInfo("自动备份已关闭（backup_auto_enabled=false），本次跳过");
            WriteTaskLog(SB.Framework.Core.BackgroundTask.TaskLogLevel.Info, "自动备份已关闭，跳过执行");
        }

        /// <summary>下次调度时间计算（总开关关闭时也返回，便于 UI 显示"任务在跑、按间隔待命"）</summary>
        private static DateTime? ComputeNextRunTime(IFreeSql fsql)
        {
            var intervalHours = GetSettingInt(fsql, "backup_interval_hours", 12);
            if (intervalHours <= 0) return null; // 不定时备份 → 没有下次
            var latest = fsql.Select<DatabaseBackup>()
                .OrderByDescending(c => c.CreatedTime)
                .First();
            if (latest == null) return AppTime.UtcNow; // 没备份过 → 下次轮询就备
            return normaliseUtc(latest.CreatedTime).AddHours(intervalHours);
        }

        /// <summary>
        /// 把读出的时间统一成 Kind=Utc。
        /// 列已是 timestamptz → Npgsql 直接给 Kind=Utc；
        /// 旧库/旧数据可能仍是 Unspecified —— 一律按 UTC 解释，
        /// **不调用 ToUniversalTime()**（那会按服务器时区再偏移，结果随机器变化）。
        /// </summary>
        private static DateTime normaliseUtc(DateTime dt)
            => dt.Kind == DateTimeKind.Utc ? dt : DateTime.SpecifyKind(dt, DateTimeKind.Utc);

        private static int GetSettingInt(IFreeSql fsql, string key, int def)
        {
            var s = fsql.Select<SystemSetting>().Where(c => c.Key == key).First();
            return s?.DataContent != null && int.TryParse(s.DataContent, out var n) ? n : def;
        }
    }
}
