using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SB.Framework.Core;
using SB.Framework.Core.Util;
using SB.Framework.WebApi.Extensions;
using System.Reflection;

namespace SB.Framework.WebApi.Controllers;

/// <summary>
/// 系统运行时信息（管理面 <c>GET /admin/verification/status</c>）。
///
/// 存在的理由：前端启动与时间展示需要一个「后端时区」的唯一真相源 ——
/// 所有时间戳后端按 UTC 存、按 <c>appsettings:TimeZone</c> 解释，前端必须按同一个时区格式化，
/// 否则会出现「后端说 8 点、页面显示 0 点」这类对不上的时间。
/// 历史上这个端点曾因控制器缺失返回 404，导致备份列表 / 运维工具页的时间全部退化成 UTC。
/// </summary>
[ApiController, Authorize(Policy = AuthSchemes.JwtAdmin), Route("admin/verification")]
public class VerificationController : ControllerBase
{
    /// <summary>进程启动时间（UTC），用开机时长反推</summary>
    // 进程启动时间（UTC）：用开机时长反推，避免在静态初始化里读墙钟
    private static readonly Lazy<DateTime> ProcessStartedAtUtc =
        new(() => AppTime.UtcNow.AddMilliseconds(-Environment.TickCount64));

    private readonly IHostEnvironment _env;

    public VerificationController(IHostEnvironment env) => _env = env;

    /// <summary>
    /// 运行状态。前端读 <c>appTimeZone</c> 做全局时间格式化。
    /// </summary>
    [HttpGet("status")]
    public object Status()
    {
        var appSettings = AppGlobal.AppSettings;
        var asm = Assembly.GetExecutingAssembly();

        return new
        {
            // 项目时区（appsettings:TimeZone），如 Asia/Shanghai —— 前端据此做全局时间格式化
            appTimeZone = AppTime.Zone.Id,
            // 当前时区下的服务器时间，便于人工比对
            serverTime = AppTime.NowInProjectZone,
            serverUtcTime = AppTime.UtcNow,
            environment = _env.EnvironmentName,
            productCn = appSettings?.ProductCn,
            productEn = appSettings?.ProductEn,
            version = asm.GetName().Version?.ToString(),
            // 进程启动时间与运行时长（排查「服务是不是刚重启过」）
            startedAt = ProcessStartedAtUtc.Value,
            uptimeSeconds = (int)(AppTime.UtcNow - ProcessStartedAtUtc.Value).TotalSeconds,
            // 后台任务总开关（对应 appsettings:RunBackgroundService）
            backgroundTasksEnabled = appSettings?.RunBackgroundService ?? false,
        };
    }
}
