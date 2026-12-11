using Microsoft.Extensions.Logging;
using SB.Framework.Core.Attribute;
using SB.Framework.Core.Util;
using SB.Framework.Models;
using SB.Framework.Core;
using PagedType = SB.Framework.Models.PagedResult<object>; // 基类有同名方法 PagedResult(...)，避免 CS0119 歧义

namespace SB.Framework.Services
{
    [AutoDependencyInjection]
    public class MemberService : BaseCrudService<Member>, IModuleInitializer
    {
        #region IModuleInitializer

        public string ModuleName => "会员管理";
        public string ModuleKey => "Member";
        public int InitOrder => 20;

        /// <summary>
        /// Member 服务不声明 owned 类型 —— MemberService 被 AppService 横向依赖，
        /// 必须始终注册，不能随模块禁用而跳过。
        /// 仅通过 GetOwnedControllerNames() 移除专属 Controller 端点(404)，服务本身保留。
        /// </summary>
        public Type[] GetOwnedTypes() => Array.Empty<Type>();

        /// <summary>MemberController 全名（位于 SB.Framework.WebApi，Services 无法 typeof 引用）。</summary>
        public string[] GetOwnedControllerNames() => new[]
        {
            "SB.Framework.WebApi.Controllers.MemberController",
        };

        public Type[] GetEntityTypes() => new[]
        {
            typeof(Member),
        };

        public List<MenuDefinition> GetMenus() => new()
        {
            new MenuDefinition
            {
                Name = "Member", Path = "/member", Component = "LAYOUT",
                Title = "会员管理", Icon = "ion:people-outline", OrderNo = 10,
                Children = new()
                {
                    new() { Name = "MemberList", Path = "/member/list", Component = "/member/List", Title = "会员列表", Icon = "ion:person-outline", OrderNo = 1 },
                    new() { Name = "MemberForm", Path = "/member/form", Component = "/member/Form", Title = "编辑会员", OrderNo = 3, HideInMenu = true },
                    new() { Name = "MemberTree", Path = "/member/tree", Component = "/member/Tree", Title = "推荐树", Icon = "ion:git-branch-outline", OrderNo = 2 },
                }
            },
        };

        #endregion

        IFreeSql _fsql;

        public MemberService(IFreeSql fsql, ILogger<MemberService> logger) : base(fsql, logger)
        {
            _fsql = fsql;
        }

        public virtual Member GetMemberById(int memberId)
        {
            return Select.Where(c => c.Id == memberId).First();
        }

        public virtual PagedType GetList(int? id = null, string? keyword = null, UserStatus? status = null,
            string field = "", string order = "", int page = 1, int pageSize = 20)
        {
            var query = Select;
            query = query.WhereIf(id.HasValue, c => c.Id == id);
            query = query.WhereIf(!string.IsNullOrEmpty(keyword),
                c => c.Username.Contains(keyword!) || c.Name.Contains(keyword!));
            query = query.WhereIf(status.HasValue, c => c.Status == status!.Value);
            query = ApplySorting(query, field, order);

            var members = query.Count(out long dataCount).Page(page, pageSize).ToList();
            if (members.Count == 0)
                return PagedType.From(new List<object>(), dataCount);

            // 查询邀请人名称
            var parentIds = members.Where(m => m.ParentId.HasValue).Select(m => m.ParentId!.Value).Distinct().ToList();
            var parentMap = parentIds.Count > 0
                ? _fsql.Select<Member>().Where(m => parentIds.Contains(m.Id))
                    .ToList(m => new { m.Id, m.Username })
                    .ToDictionary(m => m.Id, m => m.Username)
                : new Dictionary<int, string>();

            // 查询直接下级数量
            var memberIds = members.Select(m => m.Id).ToList();
            var directChildren = _fsql.Select<Member>()
                .Where(m => m.ParentId.HasValue && memberIds.Contains(m.ParentId.Value))
                .ToList(m => m.ParentId!.Value);
            var directCountMap = directChildren.GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());

            var data = members.Select(m => new
            {
                m.Id, m.Username, m.Name,
                Avatar = m.Avatar,
                m.Status, m.InvitationCode,
                m.CreatedTime, m.LastOnlineTime,
                m.ParentId,
                ParentName = m.ParentId.HasValue && parentMap.ContainsKey(m.ParentId.Value) ? parentMap[m.ParentId.Value] : null,
                DirectInviteCount = directCountMap.ContainsKey(m.Id) ? directCountMap[m.Id] : 0,
            }).ToList();

            return PagedType.From(data, dataCount);
        }

        /// <summary>
        /// 获取会员树形结构数据（指定会员及其所有后代）
        /// </summary>
        public virtual object GetMemberTree(int memberId)
        {
            var root = Select.Where(c => c.Id == memberId).First();
            if (root == null)
                throw ApiException.BusinessRule("用户不存在");

            var descendants = Select
                .Where(c => c.AncestryPath!.Contains($"/{memberId}/"))
                .ToList(c => new
                {
                    c.Id, c.ParentId, c.Username, c.Name, c.InvitationCode, c.CreatedTime, c.Status
                });

            var childCountMap = descendants.Where(d => d.ParentId.HasValue)
                .GroupBy(d => d.ParentId!.Value)
                .ToDictionary(g => g.Key, g => g.Count());

            var rootDirectCount = descendants.Count(d => d.ParentId == memberId);

            return new
            {
                root = new
                {
                    root.Id, root.Username, root.Name, root.InvitationCode,
                    root.CreatedTime, root.Status, DirectChildCount = rootDirectCount
                },
                descendants = descendants.Select(d => new
                {
                    d.Id, d.ParentId, d.Username, d.Name, d.InvitationCode,
                    d.CreatedTime, d.Status,
                    DirectChildCount = childCountMap.ContainsKey(d.Id) ? childCountMap[d.Id] : 0
                }),
            };
        }

        /// <summary>
        /// 获取直接子级会员列表（懒加载树用）
        /// </summary>
        public virtual object GetChildren(int? parentId)
        {
            var query = parentId.HasValue
                ? Select.Where(c => c.ParentId == parentId.Value)
                : Select.Where(c => c.ParentId == null);

            var members = query.OrderByDescending(c => c.CreatedTime).ToList();
            var memberIds = members.Select(m => m.Id).ToList();

            var childCounts = memberIds.Count > 0
                ? _fsql.Select<Member>()
                    .Where(m => m.ParentId.HasValue && memberIds.Contains(m.ParentId.Value))
                    .ToList(m => m.ParentId!.Value)
                    .GroupBy(id => id)
                    .ToDictionary(g => g.Key, g => g.Count())
                : new Dictionary<int, int>();

            var data = members.Select(m => new
            {
                m.Id, m.Username, m.Name, m.InvitationCode, m.Status,
                m.CreatedTime, m.ParentId,
                DirectChildCount = childCounts.ContainsKey(m.Id) ? childCounts[m.Id] : 0,
                IsLeaf = !childCounts.ContainsKey(m.Id),
            });

            return data;
        }

        public virtual Member Create(Member member)
        {
            if (string.IsNullOrWhiteSpace(member.Username))
                throw ApiException.BusinessRule("用户名不能为空");

            if (string.IsNullOrWhiteSpace(member.Password))
                throw ApiException.BusinessRule("密码不能为空");

            var existing = Select.Where(c => c.Username == member.Username).First();
            if (existing != null)
                throw ApiException.BusinessRule($"用户名 {member.Username} 已存在");

            member.Password = PasswordUtil.EncryptPassword(member.Password);

            // 邀请码：后台新增会员时自动随机生成（8 位大写字母数字），保证唯一
            member.InvitationCode = GenerateInvitationCode();

            // 推荐人（可选）：给了就建立上下级与祖先链，没给就是根节点
            // AncestryPath 语义 =「我的所有祖先」的 Id 链，格式 /祖父/父/，**不含自己**
            // （查询下级用 Contains("/{memberId}/")，见 GetReferralTree / 统计处）
            if (member.ParentId.HasValue && member.ParentId.Value > 0)
            {
                var parent = Select.Where(c => c.Id == member.ParentId.Value).First();
                if (parent == null)
                    throw ApiException.BusinessRule($"推荐人不存在（Id={member.ParentId}）");

                member.AncestryPath = string.IsNullOrEmpty(parent.AncestryPath)
                    ? $"/{parent.Id}/"
                    : $"{parent.AncestryPath}{parent.Id}/";
            }
            else
            {
                member.ParentId = null;
                member.AncestryPath = null;
            }

            member.CreatedTime = AppTime.Now;
            member = Insert(member);
            return member;
        }

        /// <summary>
        /// 生成唯一邀请码：8 位大写十六进制（去掉了易混淆的语义，纯随机）
        /// </summary>
        private string GenerateInvitationCode()
        {
            var code = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
            // 极小概率撞码，重试几次即可
            var retry = 0;
            while (Select.Where(c => c.InvitationCode == code).Any())
            {
                code = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
                if (++retry > 10)
                    throw ApiException.BusinessRule("生成邀请码失败，请重试");
            }
            return code;
        }

        public virtual void Edit(Member member)
        {
            var existing = Select.Where(c => c.Id == member.Id).First();
            if (existing == null)
                throw ApiException.BusinessRule("用户不存在");

            // 用户名是登录凭据，编辑时若改了要查重
            if (!string.IsNullOrWhiteSpace(member.Username) && member.Username != existing.Username)
            {
                if (Select.Where(c => c.Username == member.Username && c.Id != member.Id).Any())
                    throw ApiException.BusinessRule($"用户名 {member.Username} 已存在");
                existing.Username = member.Username;
            }

            if (member.Name != null) existing.Name = member.Name;
            if (member.Avatar != null) existing.Avatar = member.Avatar;
            existing.Status = member.Status;

            // 邀请码允许手工修正（留空则保持原值）
            if (!string.IsNullOrWhiteSpace(member.InvitationCode) && member.InvitationCode != existing.InvitationCode)
            {
                if (Select.Where(c => c.InvitationCode == member.InvitationCode && c.Id != member.Id).Any())
                    throw ApiException.BusinessRule($"邀请码 {member.InvitationCode} 已被占用");
                existing.InvitationCode = member.InvitationCode;
            }

            // 推荐人：undefined 语义由前端传 null/不传表示“不修改”，传 0 表示“清空上级”
            if (member.ParentId.HasValue)
            {
                if (member.ParentId.Value <= 0)
                {
                    existing.ParentId = null;
                    existing.AncestryPath = null;
                }
                else if (member.ParentId.Value != existing.ParentId)
                {
                    if (member.ParentId.Value == member.Id)
                        throw ApiException.BusinessRule("不能把自己设为推荐人");

                    var parent = Select.Where(c => c.Id == member.ParentId.Value).First();
                    if (parent == null)
                        throw ApiException.BusinessRule($"推荐人不存在（Id={member.ParentId}）");

                    // 防止环形：新上级的祖先链里不能包含自己
                    if (!string.IsNullOrEmpty(parent.AncestryPath)
                        && parent.AncestryPath.Contains($"/{member.Id}/"))
                        throw ApiException.BusinessRule("不能把下级设为推荐人（会形成循环）");

                    existing.ParentId = member.ParentId;
                    // 同样不含自己：/新上级的所有祖先/新上级/
                    existing.AncestryPath = string.IsNullOrEmpty(parent.AncestryPath)
                        ? $"/{parent.Id}/"
                        : $"{parent.AncestryPath}{parent.Id}/";
                }
            }

            Update(existing);
        }

        /// <summary>
        /// 重置登录密码
        /// </summary>
        public virtual void ResetPassword(int id, string newPassword)
        {
            var member = Select.Where(c => c.Id == id).First();
            if (member == null)
                throw ApiException.BusinessRule("用户不存在");

            member.Password = PasswordUtil.EncryptPassword(newPassword);
            member.TokenVersion += 1; // 改密码后所有旧 token 立即失效
            UpdateDiy.UpdateColumns(c => new { c.Password, c.TokenVersion }).SetSource(member).ExecuteAffrows();
        }

        /// <summary>
        /// 设置会员账户状态（封禁 / 解封）。
        /// 单独一个方法而不是复用 Edit：Edit 里 Status 是无条件覆盖，
        /// 前端只传 id+status 时容易把其它字段带成默认值；这里只动 Status 一列。
        /// 封禁时递增 TokenVersion，让该用户已登录的 token 立即失效（否则封了还能继续用）。
        /// </summary>
        public virtual void SetStatus(int id, UserStatus status)
        {
            var member = Select.Where(c => c.Id == id).First();
            if (member == null)
                throw ApiException.BusinessRule("用户不存在");

            if (member.Status == status)
                return;

            member.Status = status;
            if (status == UserStatus.Banned)
            {
                member.TokenVersion += 1;
                UpdateDiy.UpdateColumns(c => new { c.Status, c.TokenVersion }).SetSource(member).ExecuteAffrows();
            }
            else
            {
                UpdateDiy.UpdateColumns(c => c.Status).SetSource(member).ExecuteAffrows();
            }
        }

        /// <summary>
        /// 获取会员推荐树
        /// </summary>
        public virtual object GetReferralTree(int memberId)
        {
            var member = Select.Where(c => c.Id == memberId).First();
            if (member == null)
                throw ApiException.BusinessRule("用户不存在");

            var ancestors = new List<object>();
            if (!string.IsNullOrEmpty(member.AncestryPath))
            {
                var ancestorIds = member.AncestryPath.Trim('/').Split('/')
                    .Where(s => int.TryParse(s, out _))
                    .Select(int.Parse)
                    .ToList();

                if (ancestorIds.Count > 0)
                {
                    var ancestorMembers = _fsql.Select<Member>()
                        .Where(m => ancestorIds.Contains(m.Id))
                        .ToList();

                    ancestors = ancestorIds
                        .Select(id => ancestorMembers.FirstOrDefault(m => m.Id == id))
                        .Where(m => m != null)
                        .Select(m => (object)new { m!.Id, m.Username, m.Name })
                        .ToList();
                }
            }

            var children = Select.Where(c => c.ParentId == memberId)
                .ToList(c => new { c.Id, c.Username, c.Name, c.CreatedTime });

            var totalDescendants = Select.Where(c => c.AncestryPath!.Contains($"/{memberId}/")).Count();

            return new
            {
                member = new { member.Id, member.Username, member.Name, member.ParentId, member.AncestryPath },
                ancestors,
                children,
                totalDescendants,
            };
        }

        /// <summary>
        /// 会员搜索（下拉选择用）
        /// </summary>
        public virtual object Search(string? keyword = null, int limit = 20)
        {
            var query = Select;

            if (!string.IsNullOrEmpty(keyword))
            {
                if (int.TryParse(keyword, out int id))
                    query = query.Where(c => c.Id == id || c.Username.Contains(keyword) || c.Name.Contains(keyword));
                else
                    query = query.Where(c => c.Username.Contains(keyword) || c.Name.Contains(keyword));
            }
            else
            {
                limit = 10;
            }

            var list = query.OrderByDescending(c => c.LastOnlineTime).Take(limit).ToList(c => new
            {
                c.Id,
                c.Username,
                c.Name,
                c.Avatar,
            });

            return list;
        }
    }
}
