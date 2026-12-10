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

## 五、发布状态（2026-12-10 已部分恢复）

### ✅ 已发布：内网 BaGet `192.168.2.110:8082`

`SB.Framework.Core 0.5.1` 与 `SB.Framework.Services 0.5.4` 已推送并核验：

- `GET /v3/package/sb.framework.core/index.json` → `["0.5.0","0.5.1"]`
- `GET /v3/package/sb.framework.services/index.json` → `["0.5.1","0.5.2","0.5.3","0.5.4"]`
- 回下载 nupkg 核对：nuspec `<version>` 正确；`SB.Framework.Services.dll` 内含
  `IsAutoBackupEnabled` / `CreateAndUploadManuallyAsync` / `AutoBackupDisabledMessage`
- 消费侧实测：net10.0 工程引用 `Core 0.5.1` + `Services 0.5.4`，restore + build 通过（0 错 0 警）

> ⚠️ 包目标框架是 **net10.0**——派生项目若是 net9.0 会报 `NU1202`，不是包坏了。

根因不是"key 全失效"，而是 `scripts/pack-push.sh` 的 BaGet 地址早已过期
（`nuget.saibo.club` → 404，`192.168.10.68` → 不可达），连到不存在的库自然 401。脚本已修正：

| 位置 | 旧值 | 现值 |
|---|---|---|
| `SOURCE_BAGET_HTTPS` | `nuget.saibo.club`（404） | `https://baget.saibo.club/v3/index.json` |
| `SOURCE_BAGET_HTTP` | `192.168.10.68`（不可达） | `http://192.168.2.110:8082/v3/index.json` |
| 内置 BaGet key 默认值 | `d77f86f…`（已失效） | 110 上 baget 容器当前 key |

日常发布命令（key 自动从凭据文件读，仍需手输则用 `--api-key`）：

```bash
cd /root/saibo/sb/sb-framework
./scripts/pack-push.sh --source baget --source-http                                   # 发内网
./scripts/pack-push.sh --source baget --source-http --project SB.Framework.Core       # 单包
```

### ❌ 仍未发布：公网 nuget.org

`~/.config/sb-framework/nuget-credentials` 的 `NUGET_ORG_API_KEY` 实测 **403
`The specified API key is invalid, has expired, or does not have permission`**（2026-12-10 复测）。
nuget.org 上 `Core` 仍只有 0.5.0、`Services` 只有 0.5.1–0.5.3 —— **外部使用者还拿不到本次升级**。

需到 https://www.nuget.org/account/apikeys 重新签发（Scope: Push new packages and package versions，
Glob pattern 填 `SB.*`），写回凭据文件后执行：

```bash
cd /root/saibo/sb/sb-framework/dist/nupkgs
dotnet nuget push SB.Framework.Core.0.5.1.nupkg     --source https://api.nuget.org/v3/index.json --api-key <新key>
dotnet nuget push SB.Framework.Services.0.5.4.nupkg --source https://api.nuget.org/v3/index.json --api-key <新key>
```

（或直接 `./scripts/pack-push.sh --source nuget`，key 从凭据文件读。）

### 派生项目切换（内网已可用）

PM 按 `fe48e7b` 改 csproj 后即可 `dotnet publish`。内网源已核验能还原新版本；
**重新构建**出的容器里 `SB.Framework.Services.dll` 才会含上述三个新 API
（2026-12-10 检查 agenthub / linkvault / dramafloow 三个线上容器，均为旧版，0 命中）。

## 六、回滚

- 框架：`git revert c661d3a`，版本号退回 Core 0.5.0 / Services 0.5.3
- PM：`git revert fe48e7b`（csproj 引用退回旧版）
- **内网 BaGet 已发布 0.5.1 / 0.5.4**：只要没有派生项目切到新版本，线上运行时不受影响。
  BaGet 不支持删版本，如需彻底撤回须在 BaGet 数据目录处理（`/root/docker/baget/data`）。
- **nuget.org 未发布**，公网侧无需回滚。
- 派生项目若要回退：把 csproj 版本改回 0.5.0 / 0.5.3 重新 restore + 部署即可（内网仍保留旧版本）。
