using Microsoft.Extensions.Logging;
using SB.Framework.Core.Attribute;
using SB.Framework.Core.Util;
using SB.Framework.Models;

namespace SB.Framework.Services
{
    [AutoDependencyInjection]
    public class EmailService : IEmailService, IModuleInitializer
    {
        #region IModuleInitializer

        public string ModuleName => "邮件管理";
        public string ModuleKey => "Email";
        public int InitOrder => 30;

        /// <summary>
        /// Email 服务不声明 owned 类型 —— EmailService/EmailProviderFactory/EmailRateLimitService
        /// 被 ApiController(IVerificationCodeService) 横向依赖，必须始终注册，不能随模块禁用而跳过。
        /// 仅通过 GetOwnedControllerNames() 移除专属 Controller 端点(404)，服务本身保留。
        /// </summary>
        public Type[] GetOwnedTypes() => Array.Empty<Type>();

        /// <summary>EmailConfigController 全名（位于 SB.Framework.WebApi，Services 无法 typeof 引用）。</summary>
        public string[] GetOwnedControllerNames() => new[]
        {
            "SB.Framework.WebApi.Controllers.EmailConfigController",
        };

        public Type[] GetEntityTypes() => new[]
        {
            typeof(EmailConfig), typeof(EmailTemplate),
            typeof(EmailVerificationCode), typeof(EmailLog),
        };

        public List<MenuDefinition> GetMenus() => new()
        {
            new MenuDefinition
            {
                Name = "Email", Path = "/email", Component = "LAYOUT",
                Title = "邮件管理", Icon = "ion:mail-outline", OrderNo = 80,
                Children = new()
                {
                    new() { Name = "EmailConfig", Path = "/email/config", Component = "/email/config/index", Title = "邮件配置", Icon = "ion:settings-outline", OrderNo = 1 },
                    new() { Name = "EmailTemplate", Path = "/email/template", Component = "/email/template/index", Title = "邮件模板", Icon = "ion:document-text-outline", OrderNo = 2 },
                    new() { Name = "EmailLog", Path = "/email/log", Component = "/email/log/index", Title = "发送日志", Icon = "ion:list-outline", OrderNo = 3 },
                }
            },
        };

        #endregion

        private readonly IFreeSql _fsql;
        private readonly ILogger<EmailService> _logger;
        private readonly IEmailProviderFactory _providerFactory;

        public EmailService(
            IFreeSql fsql,
            ILogger<EmailService> logger,
            IEmailProviderFactory providerFactory)
        {
            _fsql = fsql;
            _logger = logger;
            _providerFactory = providerFactory;
        }

        /// <summary>
        /// 发送邮件。成功返回（void），失败抛 <see cref="ApiException"/>；无论成败都落一条发送日志。
        /// </summary>
        public async Task SendEmailAsync(string to, string subject, string body, bool isHtml = true)
        {
            var provider = _providerFactory.GetCurrentProvider();
            var providerType = _providerFactory.GetCurrentProviderType();

            try
            {
                await provider.SendEmailAsync(to, subject, body, isHtml);
            }
            catch (Exception ex)
            {
                await LogEmailAsync(0, to, subject, body, EmailStatus.Failed,
                    ex.Message, providerType.ToString());
                throw;
            }

            await LogEmailAsync(0, to, subject, body, EmailStatus.Sent,
                null, providerType.ToString());
        }

        /// <summary>
        /// 按模板发送邮件。成功返回（void），模板不存在或发送失败抛 <see cref="ApiException"/>。
        /// </summary>
        public async Task SendTemplateEmailAsync(string to, string templateCode, Dictionary<string, string> parameters)
        {
            var template = await _fsql.Select<EmailTemplate>()
                .Where(t => t.Code == templateCode && t.IsActive)
                .FirstAsync();

            if (template == null)
                throw ApiException.BusinessRule($"模板 {templateCode} 不存在或未激活");

            var subject = RenderTemplate(template.Subject, parameters);
            var body = RenderTemplate(template.Body, parameters);

            await SendEmailAsync(to, subject, body, true);
        }

        private string RenderTemplate(string template, Dictionary<string, string> parameters)
        {
            if (parameters == null || parameters.Count == 0)
                return template;

            var result = template;
            foreach (var param in parameters)
            {
                result = result.Replace($"{{{{{param.Key}}}}}", param.Value);
            }
            return result;
        }

        private async Task LogEmailAsync(int templateId, string to, string subject, string body,
            EmailStatus status, string? errorMessage, string? provider = null)
        {
            try
            {
                var log = new EmailLog
                {
                    TemplateId = templateId,
                    ToEmail = to,
                    Subject = subject,
                    Body = body,
                    Status = status,
                    ErrorMessage = errorMessage,
                    Provider = provider,
                    SentAt = status == EmailStatus.Sent ? AppTime.UtcNow : null,
                    CreatedAt = AppTime.UtcNow
                };

                await _fsql.Insert(log).ExecuteAffrowsAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "记录邮件日志失败");
            }
        }
    }
}
