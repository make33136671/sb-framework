using SB.Framework.Models;

namespace SB.Framework.Services
{
    public interface IEmailProvider
    {
        /// <summary>发送邮件；失败抛 <see cref="ApiException"/></summary>
        Task SendEmailAsync(string to, string subject, string body, bool isHtml = true);
        Task<bool> IsConfiguredAsync();
    }
}
