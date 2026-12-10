using System.Dynamic;
using Microsoft.AspNetCore.Authorization;
using SB.Framework.WebApi.Extensions;
using SB.Framework.Core.Attribute;
using Microsoft.AspNetCore.Mvc;
using SB.Framework.Core.Expand;
using SB.Framework.Core.Util;
using SB.Framework.Models;
using SB.Framework.Services;
using System.IO;

namespace SB.Framework.WebApi.Controllers;

/// <summary>
/// appsettings.json 管理端点。
/// 所有 endpoint 要求 JwtAdmin（密码登录,或 FullAccess 的 sk_ 访问令牌;旧 X-Master-Key 通道已废），改动会写文件 + 历史 .bak。
/// 保存 / 上传 / 回滚后默认触发 AppShutdownHelper.GracefulStop，让 systemd 拉起新进程加载最新配置。
/// </summary>
[ApiController]
[Authorize(Policy = AuthSchemes.JwtAdmin)]
[Route("admin/appsettings")]
public class AppSettingsController : Controller
{
    private readonly AppSettingsService _service;
    private readonly IHostApplicationLifetime _appLifetime;

    public AppSettingsController(AppSettingsService service, IHostApplicationLifetime appLifetime)
    {
        _service = service;
        _appLifetime = appLifetime;
    }

    /// <summary>取当前 appsettings.json 原文 + 解析对象 + 元数据</summary>
    [HttpGet("get")]
    public object Get() => _service.Get();

    /// <summary>下载 appsettings.json（PhysicalFile，浏览器另存为）</summary>
    /// <exception cref="ApiException">配置文件不存在（404）</exception>
    [HttpGet("download")]
    public IActionResult Download()
    {
        var path = _service.AppSettingsPath;
        if (!System.IO.File.Exists(path))
            throw ApiException.NotFound("配置文件不存在");

        return PhysicalFile(path, "application/json", "appsettings.json");
    }

    /// <summary>
    /// 保存新内容（接收 raw JSON 字符串）。
    /// restart=true 时调 AppShutdownHelper.GracefulStop 重启生效。
    /// </summary>
    [HttpPost("save")]
    public object Save([FromBody] SaveAppSettingsRequest req)
    {
        var op = HttpContext.User.Username();
        var result = _service.Save(req.RawText, op);
        if (req.Restart)
        {
            AppShutdownHelper.GracefulStop(_appLifetime);
            // 恢复：旧实现返回「保存结果 + 重启标记 + 提示文案」的合并对象，不能只回重启标记
            return MergeSaveResult(result, new
            {
                restartScheduled = true,
                message = "已保存，应用将在 1.5 秒后优雅重启",
            });
        }
        return result;
    }

    /// <summary>
    /// 上传 appsettings.json（multipart 整文件替换）。
    /// 内容会先 JSON 校验通过才接受。restart 参数同 Save（走查询串 <c>?restart=false</c>）。
    /// </summary>
    [HttpPost]
    [RequestSizeLimit(2 * 1024 * 1024)]
    [AllowMultipart("appsettings.json 整文件替换，必须走 multipart/form-data")]
    public async Task<object> Upload([FromForm] IFormFile file, [FromQuery] bool restart = true)
    {
        if (file == null || file.Length == 0)
            throw ApiException.BusinessRule("请选择文件");

        if (!file.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            throw ApiException.BusinessRule("仅支持 .json 文件");

        string text;
        using (var reader = new StreamReader(file.OpenReadStream()))
        {
            text = await reader.ReadToEndAsync();
        }

        var op = HttpContext.User.Username();
        var result = _service.Save(text, $"{op}（上传 {file.FileName}）");
        if (restart)
        {
            AppShutdownHelper.GracefulStop(_appLifetime);
            // 恢复：与 Save 一致，旧实现返回「重启标记 + 提示文案」对象主体
            return new { restartScheduled = true, message = "已上传保存，应用将在 1.5 秒后优雅重启" };
        }
        return result;
    }

    /// <summary>Diff 预览：返回当前原文 + 提交的新内容，前端做差异展示</summary>
    [HttpPost("diff")]
    public object Diff([FromBody] SaveAppSettingsRequest req) => _service.Diff(req.RawText);

    /// <summary>历史 .bak 列表（时间倒序，最多 30 条）</summary>
    [HttpGet("history")]
    public object History() => _service.History();

    /// <summary>查看指定 .bak 内容</summary>
    [HttpGet("historycontent")]
    public object HistoryContent(string fileName) => _service.HistoryContent(fileName);

    /// <summary>
    /// 回滚到指定 .bak。
    /// 当前 appsettings.json 会先存为新 .bak，然后覆盖回 .bak 内容。restart 参数同 Save。
    /// </summary>
    [HttpPost("rollback")]
    public object Rollback([FromBody] RollbackRequest req)
    {
        var op = HttpContext.User.Username();
        var result = _service.Rollback(req.FileName, op);
        if (req.Restart)
        {
            AppShutdownHelper.GracefulStop(_appLifetime);
            // 恢复：回滚成功结果 + 重启标记，旧实现返回合并对象
            return MergeSaveResult(result, new
            {
                restartScheduled = true,
                message = "已回滚，应用将在 1.5 秒后优雅重启",
            });
        }
        return result;
    }

    /// <summary>
    /// 把 <see cref="AppSettingsService"/> 返回的匿名对象与附加字段合并成一个扁平对象
    /// （复刻旧 <c>Result.Success(new { ((dynamic)result.Data!).path, ..., restartScheduled })</c> 的响应形状）。
    /// </summary>
    private static object MergeSaveResult(object? saveResult, object? extra)
    {
        var merged = new ExpandoObject() as IDictionary<string, object?>;
#pragma warning disable SB0001 // 反射展开匿名对象，避免依赖 dynamic（无需 Microsoft.CSharp 运行时绑定）
        if (saveResult != null)
            foreach (var p in saveResult.GetType().GetProperties())
                merged[p.Name] = p.GetValue(saveResult);
        if (extra != null)
            foreach (var p in extra.GetType().GetProperties())
                merged[p.Name] = p.GetValue(extra);
#pragma warning restore SB0001
        return merged;
    }
}

/// <summary>保存 appsettings.json 请求体</summary>
public sealed record SaveAppSettingsRequest
{
    /// <summary>新的 JSON 全文</summary>
    public string RawText { get; set; } = "";
    /// <summary>保存后是否优雅重启以生效（默认 true）</summary>
    public bool Restart { get; set; } = true;
}

/// <summary>回滚 appsettings.json 请求体</summary>
public sealed record RollbackRequest
{
    /// <summary>历史 .bak 文件名</summary>
    public string FileName { get; set; } = "";
    /// <summary>回滚后是否优雅重启以生效（默认 true）</summary>
    public bool Restart { get; set; } = true;
}
