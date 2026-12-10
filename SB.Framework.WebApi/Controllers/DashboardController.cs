using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using SB.Framework.WebApi.Extensions;
using SB.Framework.Models;
using SB.Framework.Services;

namespace SB.Framework.WebApi.Controllers
{
    [ApiController, Authorize(AuthenticationSchemes = AuthSchemes.JwtAdmin), Route("[controller]/[action]")]
    public class DashboardController : Controller
    {
        private readonly DashboardService _service;

        public DashboardController(DashboardService service)
        {
            _service = service;
        }

        /// <summary>仪表盘总览</summary>
        [HttpGet]
        public object Overview() => _service.GetOverview();

        /// <summary>会员增长趋势</summary>
        [HttpGet]
        public object MemberTrend(int days = 30) => _service.GetMemberTrend(days);

        /// <summary>会员状态分布</summary>
        [HttpGet]
        public object MemberDistribution() => _service.GetMemberDistribution();

        /// <summary>最近登录记录</summary>
        [HttpGet]
        public object RecentLogins(int limit = 10) => _service.GetRecentLogins(limit);

        /// <summary>最近注册会员</summary>
        [HttpGet]
        public object RecentMembers(int limit = 10) => _service.GetRecentMembers(limit);

        /// <summary>待审核实名</summary>
        [HttpGet]
        public object PendingRealNames(int limit = 10) => _service.GetPendingRealNames(limit);

        /// <summary>登录趋势</summary>
        [HttpGet]
        public object LoginTrend(int days = 7) => _service.GetLoginTrend(days);
    }
}
