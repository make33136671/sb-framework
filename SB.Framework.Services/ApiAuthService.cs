using FreeSql;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using SB.Framework.Core.Attribute;
using SB.Framework.Core.Authentication;
using SB.Framework.Core.Authentication.Jwt;
using SB.Framework.Core.Expand;
using SB.Framework.Core.Util;
using SB.Framework.Models;
using System.Security.Claims;

namespace SB.Framework.Services
{
    [AutoDependencyInjection]
    public class ApiAuthService : BaseRepository<Member>
    {
        IFreeSql _fsql;
        ILogger<ApiAuthService> _logger;
        IHttpContextAccessor _httpContextAccessor;
        IMemoryCache _cache;
        JwtToken _jwtToken;
        IAppTokenIssuer _appTokenIssuer;
        AppLoginService _appLogin;

        public ApiAuthService(IFreeSql fsql, ILogger<ApiAuthService> logger,
            IHttpContextAccessor httpContextAccessor, IMemoryCache cache,
            JwtToken jwtToken, IAppTokenIssuer appTokenIssuer, AppLoginService appLogin) : base(fsql)
        {
            _fsql = fsql;
            _logger = logger;
            _httpContextAccessor = httpContextAccessor;
            _cache = cache;
            _jwtToken = jwtToken;
            _appTokenIssuer = appTokenIssuer;
            _appLogin = appLogin;
        }

        private int GetCurrentUserId()
        {
            return _httpContextAccessor.HttpContext.User.Id();
        }

        private string GenerateInvitationCode()
        {
            var code = Guid.NewGuid().ToString("N").Substring(0, 8).ToUpper();
            while (Select.Where(c => c.InvitationCode == code).Any())
            {
                code = Guid.NewGuid().ToString("N").Substring(0, 8).ToUpper();
            }
            return code;
        }

        /// <summary>
        /// H5用户登录
        /// </summary>
        public virtual async Task<object> Login(string username, string password)
        {
            if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
                throw ApiException.BusinessRule("请输入用户名和密码");

            Member user = Select.Where(c => c.Username == username).First();

            var ctx = _httpContextAccessor.HttpContext;

            if (user == null || !PasswordUtil.VerifyPassword(password, user.Password))
            {
                // 记录失败登录日志
                if (user != null)
                {
                    _fsql.Insert(new LoginLog
                    {
                        UserId = user.Id,
                        UserType = 0,
                        Username = username,
                        IpAddress = ctx?.Connection?.RemoteIpAddress?.ToString(),
                        UserAgent = ctx?.Request?.Headers["User-Agent"].ToString(),
                        Status = 1,
                        CreateTime = AppTime.Now
                    }).ExecuteAffrows();
                }
                throw ApiException.BusinessRule("账号或密码错误");
            }

            if (user.Status != UserStatus.Active)
                throw ApiException.BusinessRule("账号已被封禁");

            user.LastOnlineTime = AppTime.Now;
            UpdateDiy.UpdateColumns(c => c.LastOnlineTime).SetSource(user).ExecuteAffrows();

            // Id / Username / jti / TokenVersion 由 IAppTokenIssuer 自动添加，这里只补业务 claim
            var claimList = new List<Claim>()
            {
                new Claim("UserType", "Member"),
            };

            var (accessToken, _) = await _appTokenIssuer.IssueAsync(user, claimList);
            _cache.Set(user.Id.ToString(), accessToken);

            // 写入登录日志
            _fsql.Insert(new LoginLog
            {
                UserId = user.Id,
                UserType = 0,
                Username = user.Username,
                IpAddress = ctx?.Connection?.RemoteIpAddress?.ToString(),
                UserAgent = ctx?.Request?.Headers["User-Agent"].ToString(),
                Status = 0,
                CreateTime = AppTime.Now
            }).ExecuteAffrows();

            return new
            {
                accessToken,
                userInfo = new
                {
                    user.Id,
                    user.Username,
                    user.Name,
                    Avatar = user.Avatar.ToAbsoluteUrl(ctx!)
                }
            };
        }

        /// <summary>
        /// H5用户注册
        /// </summary>
        public virtual async Task<object> Register(string username, string password, string name, string? inviteCode = null)
        {
            if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
                throw ApiException.BusinessRule("请输入用户名和密码");

            var existing = Select.Where(c => c.Username == username).First();
            if (existing != null)
                throw ApiException.BusinessRule("该用户名已被注册");

            Member? inviter = null;
            if (!string.IsNullOrWhiteSpace(inviteCode))
            {
                inviter = Select.Where(c => c.InvitationCode == inviteCode).First();
                if (inviter == null)
                    throw ApiException.BusinessRule("邀请码无效");
                if (inviter.Status != UserStatus.Active)
                    throw ApiException.BusinessRule("邀请人账号异常");
            }

            var user = new Member
            {
                Username = username,
                Password = PasswordUtil.EncryptPassword(password),
                Name = string.IsNullOrEmpty(name) ? username : name,
                Avatar = "/logo.png",
                CreatedTime = AppTime.Now,
                LastOnlineTime = AppTime.Now,
                CreditScore = 100,
                RealNameStatus = RealNameStatus.Unverified,
                InvitationCode = GenerateInvitationCode(),
                ParentId = inviter?.Id,
                AncestryPath = inviter != null
                    ? (string.IsNullOrEmpty(inviter.AncestryPath) ? $"/{inviter.Id}/" : $"{inviter.AncestryPath}{inviter.Id}/")
                    : null,
            };

            user = this.Insert(user);

            // Id / Username / jti / TokenVersion 由 IAppTokenIssuer 自动添加，这里只补业务 claim
            var claimList = new List<Claim>()
            {
                new Claim("UserType", "Member"),
            };

            var (accessToken, _) = await _appTokenIssuer.IssueAsync(user, claimList);
            _cache.Set(user.Id.ToString(), accessToken);

            var ctx = _httpContextAccessor.HttpContext;
            return new
            {
                accessToken,
                userInfo = new
                {
                    user.Id,
                    user.Username,
                    user.Name,
                    Avatar = user.Avatar.ToAbsoluteUrl(ctx!)
                }
            };
        }

        /// <summary>
        /// 忘记密码
        /// </summary>
        public virtual void ForgotPassword(string username)
        {
            if (string.IsNullOrEmpty(username))
                throw ApiException.BusinessRule("请输入注册邮箱");

            var user = Select.Where(c => c.Username == username).First();
            if (user == null)
                throw ApiException.BusinessRule("该用户不存在");

            // TODO: 发送重置密码邮件
        }

        /// <summary>
        /// 用户退出登录
        /// </summary>
        public virtual async Task Logout()
        {
            int userId = GetCurrentUserId();
            _cache.Remove(userId.ToString());

            // 吊销会话表里的当前会话（jti 失效 → 该 token 立刻不可用）
            if (userId > 0)
                await _appLogin.LogoutAsync(userId);
        }

        /// <summary>
        /// 获取当前用户信息
        /// </summary>
        public virtual object GetInfo()
        {
            int userId = GetCurrentUserId();
            var user = Select.Where(c => c.Id == userId).First();

            if (user == null)
                throw ApiException.BusinessRule("登录已失效，请重新登录");

            if (string.IsNullOrEmpty(user.InvitationCode))
            {
                user.InvitationCode = GenerateInvitationCode();
                UpdateDiy.UpdateColumns(c => c.InvitationCode).SetSource(user).ExecuteAffrows();
            }

            string? inviterName = null;
            if (user.ParentId.HasValue)
                inviterName = Select.Where(c => c.Id == user.ParentId.Value).First(c => c.Username);

            var directInviteCount = Select.Where(c => c.ParentId == userId).Count();

            var ctx = _httpContextAccessor.HttpContext;
            return new
            {
                user.Id,
                user.Username,
                user.Name,
                Avatar = user.Avatar.ToAbsoluteUrl(ctx!),
                user.CreditScore,
                user.RealNameStatus,
                user.InvitationCode,
                HasPaymentPassword = !string.IsNullOrEmpty(user.PaymentPassword),
                user.ParentId,
                InviterName = inviterName,
                DirectInviteCount = directInviteCount,
            };
        }

        public virtual void UpdateNickname(string name)
        {
            int userId = GetCurrentUserId();
            var user = Select.Where(c => c.Id == userId).First();
            if (user == null) throw ApiException.BusinessRule("用户不存在");

            user.Name = name;
            UpdateDiy.UpdateColumns(c => c.Name).SetSource(user).ExecuteAffrows();
        }

        public virtual void UpdateAvatar(string avatar)
        {
            int userId = GetCurrentUserId();
            var user = Select.Where(c => c.Id == userId).First();
            if (user == null) throw ApiException.BusinessRule("用户不存在");

            user.Avatar = avatar.ToRelativePath();
            UpdateDiy.UpdateColumns(c => c.Avatar).SetSource(user).ExecuteAffrows();
        }

        public virtual async Task ChangeLoginPassword(string oldPassword, string newPassword)
        {
            int userId = GetCurrentUserId();
            var user = Select.Where(c => c.Id == userId).First();
            if (user == null) throw ApiException.BusinessRule("用户不存在");

            if (!PasswordUtil.VerifyPassword(oldPassword, user.Password))
                throw ApiException.BusinessRule("原密码错误");

            user.Password = PasswordUtil.EncryptPassword(newPassword);
            UpdateDiy.UpdateColumns(c => c.Password).SetSource(user).ExecuteAffrows();

            // 改密属于安全变更：吊销所有旧会话，强制重新登录
            await _appLogin.ForceOfflineAsync(userId);
        }

        public virtual void ChangePaymentPassword(string oldPassword, string newPassword)
        {
            int userId = GetCurrentUserId();
            var user = Select.Where(c => c.Id == userId).First();
            if (user == null) throw ApiException.BusinessRule("用户不存在");

            if (!string.IsNullOrEmpty(user.PaymentPassword) && !PasswordUtil.VerifyPassword(oldPassword, user.PaymentPassword))
                throw ApiException.BusinessRule("原支付密码错误");

            user.PaymentPassword = PasswordUtil.EncryptPassword(newPassword);
            UpdateDiy.UpdateColumns(c => c.PaymentPassword).SetSource(user).ExecuteAffrows();
        }

        /// <summary>
        /// 提交实名认证
        /// </summary>
        public virtual void SubmitRealName(string realName, string idNumber, string idFrontImage, string idBackImage)
        {
            int userId = GetCurrentUserId();
            var user = Select.Where(c => c.Id == userId).First();
            if (user == null) throw ApiException.BusinessRule("用户不存在");

            if (user.RealNameStatus == RealNameStatus.Verified)
                throw ApiException.BusinessRule("您已完成实名认证");
            if (user.RealNameStatus == RealNameStatus.Reviewing)
                throw ApiException.BusinessRule("您的认证正在审核中，请耐心等待");

            if (string.IsNullOrEmpty(realName) || string.IsNullOrEmpty(idNumber)
                || string.IsNullOrEmpty(idFrontImage) || string.IsNullOrEmpty(idBackImage))
                throw ApiException.BusinessRule("请完善所有认证信息");

            var record = new MemberRealName
            {
                MemberId = userId,
                RealName = realName,
                IdNumber = idNumber,
                IdFrontImage = idFrontImage,
                IdBackImage = idBackImage,
                Status = RealNameStatus.Reviewing,
            };

            _fsql.Insert(record).ExecuteAffrows();

            user.RealNameStatus = RealNameStatus.Reviewing;
            UpdateDiy.UpdateColumns(c => c.RealNameStatus).SetSource(user).ExecuteAffrows();
        }

        /// <summary>
        /// 获取实名认证信息
        /// </summary>
        public virtual object GetRealNameInfo()
        {
            int userId = GetCurrentUserId();
            var user = Select.Where(c => c.Id == userId).First();
            if (user == null) throw ApiException.BusinessRule("用户不存在");

            var record = _fsql.Select<MemberRealName>()
                .Where(c => c.MemberId == userId)
                .OrderByDescending(c => c.Id)
                .First();

            if (record == null)
                return new { Status = (int)RealNameStatus.Unverified };

            var ctx = _httpContextAccessor.HttpContext;
            return new
            {
                Status = (int)record.Status,
                record.RealName,
                record.IdNumber,
                IdFrontImage = record.IdFrontImage.ToAbsoluteUrl(ctx),
                IdBackImage = record.IdBackImage.ToAbsoluteUrl(ctx),
                record.RejectReason,
                record.SubmitTime,
                record.ReviewTime,
            };
        }
    }
}
