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

        public string ModuleName => "邮件服务";  // 管理菜单已移除，仅保留发信能力（验证码/找回密码）
        public string ModuleKey => "Email";
        public int InitOrder => 30;

        /// <summary>
        /// Email 服务不声明 owned 类型 —— EmailService/EmailProviderFactory/EmailRateLimitService
        /// 被 ApiController(IVerificationCodeService) 横向依赖，必须始终注册，不能随模块禁用而跳过。
        /// 邮件管理菜单/页面/EmailConfigController 已移除，本服务仅保留发信能力。
        /// </summary>
        public Type[] GetOwnedTypes() => Array.Empty<Type>();

        public Type[] GetEntityTypes() => new[]
        {
            typeof(EmailConfig), typeof(EmailTemplate),
            typeof(EmailVerificationCode), typeof(EmailLog),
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
