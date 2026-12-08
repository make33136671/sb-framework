# 框架修复交接：后台任务「定时器只管调度，业务开关归业务」

日期：2026-12-08　　框架仓库：`/root/saibo/sb/sb-framework`　　提交：`c661d3a`

## 一、问题

PM 的「数据库自动备份」开关 `backup_auto_enabled` 关闭后，定时任务仍在备份，并持续产生大量失败日志。

根因：开关判断只写在 `DatabaseBackupTask.ShouldRunNowAsync()` 里。框架轮询循环
（`BaseBackgroundTask.ExecuteAsync`）在 `shouldRun == false` 时直接 `continue`，
**`ExecuteTaskAsync()` 里的业务判断永远没有机会执行** —— 开关的职责跑到了定时器身上。

附带问题：任务为 1 分钟轮询，环境级故障（dump 工具缺失 / pg_dump 与服务器版本不匹配）每轮都写一条 ERROR，
实测单日 1440 条、整库累积 25,384 条 `自动备份失败`。

## 二、修复后的职责划分

| 层 | 负责 | 不负责 |
|---|---|---|
| 定时器 `BaseBackgroundTask` | 轮询节奏、调度时机（节流 / cron）、熔断、执行记录 | 任何业务开关 |
| 节流钩子 `ShouldRunNowAsync` | 只管"距上次执行够不够久"等调度语义 | 业务总开关（已在代码注释中明令禁止） |
| 业务 `DatabaseBackupTask.ExecuteTaskAsync` | 读 `backup_auto_enabled`，关闭则跳过 | — |
| 业务 `DatabaseBackupService.BackupAndUploadAsync` | 再复核一次开关（兜住竞态与其他调用方） | — |
| 人工入口 `CreateAndUploadManuallyAsync` | 立即备份，**不受**自动备份总开关限制 | — |

开关关闭时：写一条 INFO「自动备份已关闭，跳过执行」（仅状态变化时写一次），
**不 dump、不写 ERROR、不计入熔断**。定时触发与「执行一次」走同一条业务判断路径。

## 三、改动清单

### 框架 `SB.Framework.Core 0.5.1`
- `BackgroundTask/BaseBackgroundTask.cs`
  - `ShouldRunNowAsync` 文档改为"只放调度语义，禁止放业务开关"并写明原因
  - 轮询循环到点即调用执行方法；跳过与失败彻底分开（跳过不计失败/不熔断）
  - 同一错误消息只在首次写 ERROR + 任务日志，重复降为 DEBUG；失败计数与熔断逻辑不变
  - 抽出 `SleepIntervalAsync`，去掉两处重复的 Delay/Cancel 处理

### 框架 `SB.Framework.Services 0.5.4`
- `BackgroundTasks/DatabaseBackupTask.cs`
  - `ShouldRunNowAsync` 移除 `backup_auto_enabled` 判断，只留 `backup_interval_hours` 节流
  - `ExecuteTaskAsync` 内判开关，关闭则跳过并按"状态变化"记 INFO
  - `NextRunTime` 只反映调度时间（开关关闭时不再返回 null，便于区分"任务停"与"任务在跑但跳过"）
- `DatabaseBackupService.cs`
  - 新增 `IsAutoBackupEnabled()`（设置表读失败时按开启处理，避免静默不备份）
  - 新增 `CreateAndUploadManuallyAsync()`（人工备份，不看总开关）
  - 新增常量 `AutoBackupDisabledMessage`
  - `BackupAndUploadAsync` 内复核开关
- `SB.Framework.WebApi/Controllers/DatabaseController.cs`
  - `Backup` 与 `/api/Database/Backup` 改调 `CreateAndUploadManuallyAsync`（人工操作不受定时开关限制）
  - **WebApi 版本未变（0.5.6）**：该改动只编译进 DLL，不改公共 API，随 Services 一起发布即可

### PM `fe48e7b`
- `Sb.Apps.Pm.Services.csproj`：`SB.Framework.Services` 0.5.3 → 0.5.4
- `Sb.Apps.Pm.WebApi.csproj`：`SB.Framework.Core` 0.5.0 → 0.5.1

## 四、验证结果

- 框架全解决方案编译通过（9 个 NU1510 既有告警，无错误）
- 运行期语义测试（`/tmp/bgtest`，用真实 `BaseBackgroundTask` 子类）全部通过：
  - 业务跳过 → 记为成功、不熔断、无 ERROR
  - 业务抛异常 → 计失败、3 次熔断、只打 1 条 ERROR（重复降 DEBUG）
  - `RunOnceAsync` 业务跳过 → 返回 Ok 而非错误
  - 业务方法每轮都被调用（开关检查有机会执行）
- PM 用新包强制 restore + 编译通过（0 错误），产物 `SB.Framework.Core 0.5.1.0` / `Services 0.5.4.0`，
  反射确认 `IsAutoBackupEnabled` / `CreateAndUploadManuallyAsync` / `AutoBackupDisabledMessage` 均在

## 五、未完成：发布被库端 API Key 拒绝 ⚠️

包已打好：`/root/saibo/sb/sb-framework/dist/nupkgs/`
（`SB.Framework.Core.0.5.1.nupkg`、`SB.Framework.Services.0.5.4.nupkg`）

两个库都拒绝推送：

| 目标 | 结果 |
|---|---|
| nuget.org | 403 `The specified API key is invalid, has expired, or does not have permission`（4 个包全拒绝，非单包问题） |
| baget.saibo.club | 401 Unauthorized（`d77f86fba8cd73cee8e4bcb3938a9fb3` 已失效） |

另：`scripts/pack-push.sh` 的 BaGet 地址常量仍是 `https://nuget.saibo.club/v3/index.json`（404），
实际主机为 `https://baget.saibo.club`，需一并修正。

**恢复发布后执行：**

```bash
cd /root/saibo/sb/sb-framework/dist/nupkgs
dotnet nuget push SB.Framework.Core.0.5.1.nupkg     --source <源> --api-key <新key>
dotnet nuget push SB.Framework.Services.0.5.4.nupkg --source <源> --api-key <新key>
```

然后 PM 侧即可按 `fe48e7b` 的 csproj 正常 `dotnet publish` 部署。

## 六、回滚

- 框架：`git revert c661d3a`，版本号退回 Core 0.5.0 / Services 0.5.3
- PM：`git revert fe48e7b`（csproj 引用退回旧版）
- 两个包均未成功发布，因此线上未受影响，无需回滚运行时
