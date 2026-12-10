using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using SB.Framework.WebApi.Extensions;
using SB.Framework.Models;
using SB.Framework.Services;
using SB.Framework.Core.Expand;

namespace SB.Framework.WebApi.Controllers
{
    [ApiController, Authorize(Policy = AuthSchemes.JwtAdmin), Route("admin/realname")]
    public class RealNameController : Controller
    {
        private readonly RealNameService _service;

        public RealNameController(RealNameService service)
        {
            _service = service;
        }

        /// <summary>
        /// 实名审核分页列表
        /// </summary>
        [HttpGet("list")]
        public PagedResult<object> List(RealNameStatus? status = null, string? keyword = null,
            string field = "", string order = "", int page = 1, int pageSize = 20)
        {
            return _service.GetList(status, keyword, field, order, page, pageSize);
        }

        /// <summary>
        /// 实名申请详情
        /// </summary>
        [HttpGet("detail")]
        public MemberRealName Detail(int id) => _service.Detail(id);

        /// <summary>
        /// 通过实名审核（纯命令，无响应体）
        /// </summary>
        [HttpPost("approve")]
        public void Approve([FromQuery] int id)
        {
            int adminId = HttpContext.User.Id();
            _service.Approve(id, adminId);
        }

        /// <summary>
        /// 驳回实名审核（纯命令，无响应体）
        /// </summary>
        [HttpPost("reject")]
        public void Reject([FromBody] RejectRealNameRequest request)
        {
            int adminId = HttpContext.User.Id();
            _service.Reject(request.Id, adminId, request.Reason);
        }

        /// <summary>驳回实名审核请求体</summary>
        public sealed record RejectRealNameRequest
        {
            /// <summary>实名申请 Id</summary>
            public int Id { get; set; } = default;
            /// <summary>驳回理由（可选）</summary>
            public string? Reason { get; set; } = null;
        }
    }
}
