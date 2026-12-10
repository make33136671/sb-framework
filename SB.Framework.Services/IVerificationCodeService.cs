using SB.Framework.Models;

namespace SB.Framework.Services
{
    /// <summary>
    /// 验证码服务接口 — 独立于邮件发送
    /// </summary>
    public interface IVerificationCodeService
    {
        /// <summary>发送验证码；限流或发送失败抛 <see cref="ApiException"/></summary>
        Task SendVerificationCodeAsync(string email, VerificationCodeType type);

        /// <summary>校验验证码；不匹配/过期抛 <see cref="ApiException"/></summary>
        Task VerifyCodeAsync(string email, string code, VerificationCodeType type);
        Task CleanExpiredCodesAsync();
    }
}
