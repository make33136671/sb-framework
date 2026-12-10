using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using SB.Framework.WebApi.Extensions;
using SB.Framework.Models;
using SB.Framework.Services;

namespace SB.Framework.WebApi.Controllers
{
    [ApiController, Authorize(AuthenticationSchemes = AuthSchemes.JwtAdmin), Route("[controller]/[action]")]
    public class MemberController : Controller
    {
        private readonly MemberService _service;

        public MemberController(MemberService service)
        {
            _service = service;
        }

        /// <summary>
        /// 会员分页列表
        /// </summary>
        [HttpGet]
        public PagedResult<object> List(int? id = null, string? keyword = null, UserStatus? status = null,
            string field = "", string order = "", int page = 1, int pageSize = 20)
        {
            return _service.GetList(id, keyword, status, field, order, page, pageSize);
        }

        /// <summary>
        /// 会员详情
        /// </summary>
        [HttpGet]
        public Member Detail(int id) => _service.Detail(id);

        /// <summary>
        /// 新增会员，返回新建的会员实体
        /// </summary>
        [HttpPost]
        public Member Add([FromBody] Member member) => _service.Create(member);

        /// <summary>
        /// 编辑会员（纯命令，无响应体）
        /// </summary>
        [HttpPost]
        public void Edit([FromBody] Member member) => _service.Edit(member);

        /// <summary>
        /// 删除会员（纯命令，无响应体）
        /// </summary>
        [HttpPost]
        public void Del([FromQuery] int id) => _service.Del(id);

        /// <summary>
        /// 重置会员密码（纯命令，无响应体）
        /// </summary>
        [HttpPost]
        public void ResetPassword([FromBody] ResetPasswordRequest request)
            => _service.ResetPassword(request.Id, request.NewPassword);

        /// <summary>
        /// 会员下拉搜索
        /// </summary>
        [HttpGet]
        public object Search(string? keyword = null, int limit = 20)
            => _service.Search(keyword, limit);

        /// <summary>
        /// 推荐关系树
        /// </summary>
        [HttpGet]
        public object ReferralTree(int memberId) => _service.GetReferralTree(memberId);

        /// <summary>
        /// 会员树（指定会员及其全部后代）
        /// </summary>
        [HttpGet]
        public object MemberTree(int memberId) => _service.GetMemberTree(memberId);

        /// <summary>
        /// 直接下级
        /// </summary>
        [HttpGet]
        public object Children(int? parentId) => _service.GetChildren(parentId);

        /// <summary>重置会员密码请求体</summary>
        public sealed record ResetPasswordRequest
        {
            /// <summary>会员 Id</summary>
            public int Id { get; set; } = default;
            /// <summary>新密码</summary>
            public string NewPassword { get; set; } = "";
        }
    }
}
