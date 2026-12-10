using FreeSql;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SB.Framework.Features;
using SB.Framework.Models;
using SB.Framework.Services;

namespace SB.Framework.WebTest.Controllers;

/// <summary>
/// 邮件场景:模板渲染预览(不出网)/ 真实发送(需在系统设置里配好 SMTP)/ 验证码全流程。
/// 框架无 DryRun 模式,渲染预览用模板替换逻辑等价演示,真发送走 IEmailService 同一代码路径。
/// 业务接口唯一载体是 JSON([FromBody] + 类型化 DTO)。
/// </summary>
[ApiController, Route("/test/email/[action]")]
public class TestEmailController : ControllerBase
{
    private readonly IEmailService _email;
    private readonly IVerificationCodeService _codes;

    public TestEmailController(IEmailService email, IVerificationCodeService codes)
    {
        _email = email;
        _codes = codes;
    }

    /// <summary>渲染预览:验证码模板占位符替换,不实际发送(无 SMTP 也能测)</summary>
    [HttpPost, AllowAnonymous]
    public object RenderPreview([FromBody] RenderPreviewRequest request)
    {
        var parameters = new Dictionary<string, string>
        {
            ["code"] = request.Code,
            ["appName"] = request.AppName,
        };
        // 模板存库(EmailTemplate 表),占位符 {{key}} 由 EmailService 替换
        var fsql = (IFreeSql)HttpContext.RequestServices.GetService(typeof(IFreeSql))!;
        var template = fsql.Select<EmailTemplate>()
            .Where(t => t.Code == "RegisterVerify" && t.IsActive)
            .First();
        if (template == null)
            throw ApiException.BusinessRule("未找到激活的 RegisterVerify 模板(可在 admin 前端 → 邮件模板里录入)");

        var body = parameters.Aggregate(template.Body,
            (acc, kv) => acc.Replace($"{{{{{kv.Key}}}}}", kv.Value));
        return new
        {
            template.Subject,
            Raw = template.Body,
            Rendered = body,
        };
    }

    /// <summary>真实发送(依赖 SMTP 配置;结果落 EmailLog 表)</summary>
    [HttpPost, AllowAnonymous]
    public async Task<object> Send([FromBody] SendEmailRequest request)
    {
        await _email.SendEmailAsync(request.To,
            string.IsNullOrWhiteSpace(request.Subject) ? "【测试台】发送测试" : request.Subject,
            string.IsNullOrWhiteSpace(request.Body)
                ? $"<p>SB Framework 测试台发送时间:{SB.Framework.Core.Util.AppTime.Now}</p>"
                : request.Body);
        return new { To = request.To, Sent = true };
    }

    /// <summary>发送验证码(6 位/5 分钟/频控)</summary>
    [HttpPost, AllowAnonymous]
    public async Task<object> SendCode([FromBody] SendCodeRequest request)
    {
        await _codes.SendVerificationCodeAsync(request.To, VerificationCodeType.Register);
        return new { To = request.To, Sent = true };
    }

    /// <summary>校验验证码</summary>
    [HttpPost, AllowAnonymous]
    public async Task<object> VerifyCode([FromBody] VerifyCodeRequest request)
    {
        await _codes.VerifyCodeAsync(request.To, request.Code, VerificationCodeType.Register);
        return new { To = request.To, Verified = true };
    }

    #region 请求 DTO

    /// <summary>模板渲染预览请求体</summary>
    public sealed record RenderPreviewRequest
    {
        /// <summary>验证码(默认 123456)</summary>
        public string Code { get; set; } = "123456";
        /// <summary>应用名(模板占位符 appName)</summary>
        public string AppName { get; set; } = "框架功能测试台";
    }

    /// <summary>真实发送邮件请求体</summary>
    public sealed record SendEmailRequest
    {
        /// <summary>收件人邮箱</summary>
        public string To { get; set; } = "";
        /// <summary>主题(空则用默认测试主题)</summary>
        public string Subject { get; set; } = "";
        /// <summary>正文 HTML(空则用默认正文)</summary>
        public string Body { get; set; } = "";
    }

    /// <summary>发送验证码请求体</summary>
    public sealed record SendCodeRequest
    {
        /// <summary>收件人邮箱</summary>
        public string To { get; set; } = "";
    }

    /// <summary>校验验证码请求体</summary>
    public sealed record VerifyCodeRequest
    {
        /// <summary>收件人邮箱</summary>
        public string To { get; set; } = "";
        /// <summary>6 位验证码</summary>
        public string Code { get; set; } = "";
    }

    #endregion
}

/// <summary>
/// 系统设施场景:插件发现清单 / 健康检查 / 登录日志 / SQL 直查(演示 SqlController 能力面)。
/// </summary>
[ApiController, Route("/test/system/[action]")]
public class TestSystemController : ControllerBase
{
    private readonly IFreeSql _fsql;

    public TestSystemController(IFreeSql fsql) => _fsql = fsql;

    /// <summary>Feature 插件体系:发现/启用/禁用全清单(黑名单关掉某插件后这里同步变化)</summary>
    [HttpGet, AllowAnonymous]
    public object Features() => new
    {
        AllScanAssemblies = FeatureRuntime.Catalog?.AllScanAssemblies
            .Select(a => a.GetName().Name).ToList(),
        Features = FeatureRuntime.Catalog?.Features.Select(f => new
        {
            f.FeatureName,
            f.Enabled,
            f.DisabledReason,
            Assembly = f.Assembly?.GetName().Name,
        }),
    };

    /// <summary>数据库连通 + 核心表计数(验证 FreeSql 装配与迁移结果)</summary>
    [HttpGet, AllowAnonymous]
    public object DbCheck()
    {
        var counts = new
        {
            Admin = _fsql.Select<Admin>().Count(),
            Menu = _fsql.Select<Menu>().Count(),
            TestOrder = _fsql.Select<TestOrder>().Count(),
            BackgroundTaskLog = _fsql.Select<BackgroundTaskLog>().Count(),
        };
        return counts;
    }

    /// <summary>最近登录日志(验证登录审计链路)</summary>
    [HttpGet, AllowAnonymous]
    public PagedResult<LoginLog> LoginLogs([FromQuery] int pageSize = 10)
    {
        var logs = _fsql.Select<LoginLog>().OrderByDescending(l => l.Id).Take(pageSize).ToList();
        return PagedResult<LoginLog>.From(logs, logs.Count, 1, pageSize);
    }
}
