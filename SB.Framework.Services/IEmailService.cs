using SB.Framework.Models;

namespace SB.Framework.Services
{
    /// <summary>
    /// 邮件服务接口 — 只负责发送邮件
    /// </summary>
    public interface IEmailService
    {
        /// <summary>发送邮件；失败抛 <see cref="ApiException"/></summary>
        Task SendEmailAsync(string to, string subject, string body, bool isHtml = true);

        /// <summary>按模板发送邮件；模板不存在或发送失败抛 <see cref="ApiException"/></summary>
        Task SendTemplateEmailAsync(string to, string templateCode, Dictionary<string, string> parameters);
    }
}
