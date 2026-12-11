using FreeSql;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SB.Feature.AccessToken.Models;
using SB.Feature.AccessToken.Services;
using SB.Framework.Core.Expand;
using SB.Framework.Models;

namespace SB.Feature.AccessToken.Controllers
{
    /// <summary>
    /// 访问令牌管理(后台 JwtAdmin)。签发 / 列表 / 详情 / 更新 / 吊销 / 审计。
    /// 提权防护:仅 super 可签发 FullAccess(god)key 或绑定到 super 账号;FullAccess 必须设有限 TTL。
    /// </summary>
    [ApiController]
    [Authorize(Policy = "JwtAdmin")]
    [Route("/admin/AccessToken/[action]")]
    public class AccessTokenController : ControllerBase
    {
        private readonly ApiKeyService _keys;
        private readonly ServiceAccountService _accounts;
        private readonly ApiKeyAuditService _audit;
        private readonly IFreeSql _fsql;
        private readonly AccessTokenOptions _opt;

        public AccessTokenController(ApiKeyService keys, ServiceAccountService accounts,
            ApiKeyAuditService audit, IFreeSql fsql, IOptions<AccessTokenOptions> opt)
        {
            _keys = keys;
            _accounts = accounts;
            _audit = audit;
            _fsql = fsql;
            _opt = opt.Value;
        }

        /// <summary>签发新 key。明文仅在本响应返回一次。</summary>
        [HttpPost]
        public CreatedKeyDto Create([FromBody] CreateApiKeyRequest request)
        {
            var name = request.Name;
            var accountId = request.AccountId;
            var serviceAccount = request.ServiceAccount;
            var scopes = request.Scopes;
            var fullAccess = request.FullAccess;
            var expiresAt = request.ExpiresAt;
            var rateLimitPerMinute = request.RateLimitPerMinute;
            var ipAllowlist = request.IpAllowlist;
            var notes = request.Notes;

            if (string.IsNullOrWhiteSpace(name)) throw ApiException.BusinessRule("name 不能为空");

            var me = _fsql.Select<Admin>().Include(a => a.AdminRole).Where(a => a.Id == User.Id()).First();
            if (me == null) throw ApiException.BusinessRule("无法识别当前操作者");
            bool isSuper = me.AdminRole?.RoleKey == "super";

            DateTime? expires = ParseDate(expiresAt);

            // FullAccess(god)提权防护
            if (fullAccess)
            {
                if (!_opt.EnableFullAccess)
                    throw ApiException.BusinessRule("FullAccess 功能未启用(Features:AccessToken:EnableFullAccess=false)");
                if (!isSuper)
                    throw ApiException.BusinessRule("仅超级管理员可签发 FullAccess key");
                if (_opt.FullAccessMaxTtlDays > 0)
                {
                    if (expires == null)
                        throw ApiException.BusinessRule($"FullAccess key 必须设置过期时间(最长 {_opt.FullAccessMaxTtlDays} 天)");
                    if (expires.Value > SB.Framework.Core.Util.AppTime.UtcNow.AddDays(_opt.FullAccessMaxTtlDays))
                        throw ApiException.BusinessRule($"FullAccess key 有效期不得超过 {_opt.FullAccessMaxTtlDays} 天");
                }
            }

            // 解析归属账号
            int targetAccountId;
            if (accountId.HasValue)
            {
                var target = _fsql.Select<Admin>().Include(a => a.AdminRole).Where(a => a.Id == accountId.Value).First();
                if (target == null) throw ApiException.BusinessRule("指定账号不存在");
                if (target.AdminRole?.RoleKey == "super" && !isSuper)
                    throw ApiException.BusinessRule("仅超级管理员可绑定到超级账号");
                targetAccountId = target.Id;
            }
            else if (!string.IsNullOrWhiteSpace(serviceAccount))
            {
                // 服务账号默认继承签发者角色(≤ 签发者权限),避免越权
                var acc = _accounts.EnsureServiceAccount(serviceAccount.Trim(), me.RoleId, me.Username);
                targetAccountId = acc.Id;
            }
            else
            {
                throw ApiException.BusinessRule("需指定 accountId(绑定已有账号)或 serviceAccount(服务账号用户名)");
            }

            var created = _keys.Create(targetAccountId, name, scopes, fullAccess, expires,
                rateLimitPerMinute, ipAllowlist, notes, me.Username);

            _audit.WriteAsync(new ApiKeyAuditLog
            {
                KeyId = created.Entity.Id,
                KeyName = created.Entity.Name,
                TokenPrefix = created.Entity.TokenPrefix,
                Action = "Created",
                Result = "Success",
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                Operator = me.Username,
                DenyReason = fullAccess ? "FullAccess" : null,
            });

            return new CreatedKeyDto
            {
                Id = created.Entity.Id,
                Name = created.Entity.Name,
                Token = created.Plaintext,           // 仅此一次
                TokenPrefix = created.Entity.TokenPrefix,
                AccountId = targetAccountId,
                Scopes = created.Entity.Scopes,
                FullAccess = created.Entity.FullAccess,
                ExpiresAt = created.Entity.ExpiresAt,
                RateLimitPerMinute = created.Entity.RateLimitPerMinute,
            };
        }

        [HttpGet]
        public PagedResult<ApiKeyDto> List(string? keyword = null, int? accountId = null, int page = 1, int pageSize = 20)
        {
            var (items, total) = _keys.List(keyword, accountId, page, pageSize);
            // 不返回 TokenHash
            var data = items.Select(ToDto).ToList();
            return PagedResult<ApiKeyDto>.From(data, total, page, pageSize);
        }

        [HttpGet]
        public ApiKeyDto Detail(int id)
        {
            var k = _keys.Detail(id);
            if (k == null) throw ApiException.NotFound("不存在");
            return ToDto(k);
        }

        [HttpPost]
        public void Update([FromBody] UpdateApiKeyRequest request)
        {
            var me = _fsql.Select<Admin>().Where(a => a.Id == User.Id()).First();
            var ok = _keys.Update(request.Id, request.Name, request.Scopes, ParseDate(request.ExpiresAt),
                request.RateLimitPerMinute, request.IpAllowlist, request.Notes, me?.Username);
            if (!ok) throw ApiException.NotFound("不存在");
            _audit.WriteAsync(new ApiKeyAuditLog { KeyId = request.Id, Action = "Updated", Result = "Success", Operator = me?.Username });
        }

        [HttpPost]
        public void Revoke([FromBody] RevokeApiKeyRequest request)
        {
            var me = _fsql.Select<Admin>().Where(a => a.Id == User.Id()).First();
            var k = _keys.Detail(request.Id);
            if (k == null) throw ApiException.NotFound("不存在");
            _keys.Revoke(request.Id, request.Reason, me?.Username);
            _audit.WriteAsync(new ApiKeyAuditLog
            {
                KeyId = request.Id, KeyName = k.Name, TokenPrefix = k.TokenPrefix,
                Action = "Revoked", Result = "Success", Operator = me?.Username, DenyReason = request.Reason,
            });
        }

        [HttpGet]
        public PagedResult<ApiKeyAuditLog> Audit(int? keyId = null, string? action = null, int page = 1, int pageSize = 20)
        {
            var (items, total) = _audit.Query(keyId, action, null, null, null, page, pageSize);
            return PagedResult<ApiKeyAuditLog>.From(items, total, page, pageSize);
        }

        private static ApiKeyDto ToDto(ApiKey k) => new()
        {
            Id = k.Id, AccountId = k.AccountId, Name = k.Name, TokenPrefix = k.TokenPrefix,
            Scopes = k.Scopes, FullAccess = k.FullAccess, IpAllowlist = k.IpAllowlist,
            ExpiresAt = k.ExpiresAt, LastUsedAt = k.LastUsedAt, RateLimitPerMinute = k.RateLimitPerMinute,
            Notes = k.Notes, CreatedBy = k.CreatedBy, ModifiedBy = k.ModifiedBy,
            RevokeReason = k.RevokeReason, CreatedTime = k.CreatedTime, UpdatedTime = k.UpdatedTime,
        };

        /// <summary>
        /// 解析时间串并规范化到 UTC（Kind=Utc）。
        /// 必须走 UtcTimeParser：前端传 'YYYY-MM-DD' 这类裸串时，直接 DateTime.TryParse
        /// 得到 Kind=Unspecified，无法与 UTC 比较，会让「过期判断」在跨时区下错位。
        /// </summary>
        private static DateTime? ParseDate(string? s)
            => SB.Framework.Core.Util.UtcTimeParser.ParseToUtc(s);

        /// <summary>签发结果。<see cref="Token"/> 是明文 key,仅本响应返回一次,之后不可再取。</summary>
        public sealed class CreatedKeyDto
        {
            public int Id { get; set; }
            public string Name { get; set; } = "";
            /// <summary>明文 key —— 仅此一次返回</summary>
            public string Token { get; set; } = "";
            public string TokenPrefix { get; set; } = "";
            public int AccountId { get; set; }
            public string? Scopes { get; set; }
            public bool FullAccess { get; set; }
            public DateTime? ExpiresAt { get; set; }
            public int? RateLimitPerMinute { get; set; }
        }

        /// <summary>key 列表 / 详情视图(刻意不含 TokenHash)。</summary>
        public sealed class ApiKeyDto
        {
            public int Id { get; set; }
            public int AccountId { get; set; }
            public string Name { get; set; } = "";
            public string TokenPrefix { get; set; } = "";
            public string? Scopes { get; set; }
            public bool FullAccess { get; set; }
            public string? IpAllowlist { get; set; }
            public DateTime? ExpiresAt { get; set; }
            public DateTime? LastUsedAt { get; set; }
            public int? RateLimitPerMinute { get; set; }
            public string? Notes { get; set; }
            public string CreatedBy { get; set; } = "";
            public string? ModifiedBy { get; set; }
            public string? RevokeReason { get; set; }
            public DateTime CreatedTime { get; set; }
            public DateTime? UpdatedTime { get; set; }
        }

        /// <summary>签发 key 请求体(原 9 个 [FromForm] 参数;框架业务接口统一 JSON)。</summary>
        public sealed class CreateApiKeyRequest
        {
            /// <summary>key 名称(必填)</summary>
            public string Name { get; set; } = "";

            /// <summary>绑定已有账号 SB_Admin.Id(与 <see cref="ServiceAccount"/> 二选一)</summary>
            public int? AccountId { get; set; }

            /// <summary>服务账号用户名(不存在则自动创建,继承签发者角色;与 <see cref="AccountId"/> 二选一)</summary>
            public string? ServiceAccount { get; set; }

            /// <summary>逗号分隔 scope 列表;null = 所有 [Scope] 端点放行</summary>
            public string? Scopes { get; set; }

            /// <summary>FullAccess(god)key —— 仅 super 可签发且需功能开关</summary>
            public bool FullAccess { get; set; }

            /// <summary>过期时间(可解析的日期字符串);FullAccess 必须设置</summary>
            public string? ExpiresAt { get; set; }

            /// <summary>每分钟请求上限(0/null = 不限)</summary>
            public int? RateLimitPerMinute { get; set; }

            /// <summary>逗号分隔的允许来源 IP/前缀</summary>
            public string? IpAllowlist { get; set; }

            /// <summary>备注</summary>
            public string? Notes { get; set; }
        }

        /// <summary>更新 key 请求体(原 7 个 [FromForm] 参数)。</summary>
        public sealed class UpdateApiKeyRequest
        {
            /// <summary>要更新的 key Id</summary>
            public int Id { get; set; }

            public string? Name { get; set; }
            public string? Scopes { get; set; }
            public string? ExpiresAt { get; set; }
            public int? RateLimitPerMinute { get; set; }
            public string? IpAllowlist { get; set; }
            public string? Notes { get; set; }
        }

        /// <summary>吊销 key 请求体(原 2 个 [FromForm] 参数)。</summary>
        public sealed class RevokeApiKeyRequest
        {
            /// <summary>要吊销的 key Id</summary>
            public int Id { get; set; }

            /// <summary>吊销原因(写入审计 DenyReason)</summary>
            public string? Reason { get; set; }
        }
    }
}
