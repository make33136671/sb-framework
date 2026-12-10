using FreeSql;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SB.Framework.Models;
using SB.Framework.WebTest.Services;

namespace SB.Framework.WebTest.Controllers;

/// <summary>
/// 订单业务场景:把 BaseCrudService / 软删过滤 / 状态机 / 缓存统计 / 操作人识别
/// 映射成可手动点击的真实业务动作。
/// 业务接口唯一载体是 JSON([FromBody] + 类型化 DTO),查询参数走 [FromQuery]。
/// </summary>
[ApiController, Route("/test/order/[action]")]
public class TestOrderController : ControllerBase
{
    private readonly TestOrderService _orders;

    public TestOrderController(TestOrderService orders) => _orders = orders;

    /// <summary>下单</summary>
    [HttpPost, AllowAnonymous]
    public Task<TestOrder> Create([FromBody] CreateOrderRequest request)
        => _orders.CreateOrderAsync(request.ProductName, request.Amount);

    /// <summary>支付(Pending→Paid,非法流转被状态机拒绝)</summary>
    [HttpPost, AllowAnonymous]
    public Task<TestOrderService.OrderActionResult> Pay([FromBody] PayOrderRequest request)
        => _orders.PayAsync(request.Id);

    /// <summary>取消(仅 Pending)</summary>
    [HttpPost, AllowAnonymous]
    public Task<TestOrderService.OrderActionResult> Cancel([FromBody] CancelOrderRequest request)
        => _orders.CancelAsync(request.Id, request.Reason);

    /// <summary>列表(BaseCrudService 分页;支持 field/order 排序)</summary>
    [HttpGet, AllowAnonymous]
    public PagedResult<TestOrder> List([FromQuery] string field = "", [FromQuery] string order = "",
        [FromQuery] int page = 1, [FromQuery] int pageSize = 10)
        => _orders.List(field, order, page, pageSize);

    /// <summary>详情(不存在时抛 404,由全局中间件映射 ProblemDetails)</summary>
    [HttpGet, AllowAnonymous]
    public TestOrder Detail([FromQuery] int id) => _orders.Detail(id);

    /// <summary>软删(ISoftDelete → 不物理删除,全局过滤自动隐藏)</summary>
    [HttpDelete, AllowAnonymous]
    public IActionResult Del([FromQuery] int id)
    {
        _orders.Del(id);
        return NoContent();
    }

    /// <summary>统计(5 秒缓存;连点两次对比命中,验证 ICacheService)</summary>
    [HttpGet, AllowAnonymous]
    public TestOrderService.OrderStatsData Stats() => _orders.Stats();

    /// <summary>直查软删数据(对比 Repository 过滤层与原生 SQL 层,证明软删数据仍在库里)</summary>
    [HttpGet, AllowAnonymous]
    public object RawDeleted([FromQuery] int id)
    {
        var fsql = (IFreeSql)HttpContext.RequestServices.GetService(typeof(IFreeSql))!;
        var viaSelect = fsql.Select<TestOrder>().Where(o => o.Id == id).First();
        var viaAdo = fsql.Ado.Query<TestOrder>(
            $"SELECT * FROM \"TEST_Order\" WHERE \"Id\" = {id}").FirstOrDefault();
        if (viaSelect == null && viaAdo == null)
            throw ApiException.BusinessRule($"Id {id} 物理层面也不存在");
        return new
        {
            ViaRepositorySelect = viaSelect,
            ViaRawSql = viaAdo,
            说明 = "viaSelect 为空说明过滤发生在 FreeSql 全局过滤器之外的一层(viaAdo 才是物理真相)",
        };
    }

    #region 请求 DTO

    /// <summary>下单请求体</summary>
    public sealed record CreateOrderRequest
    {
        /// <summary>商品名</summary>
        public string ProductName { get; set; } = "";
        /// <summary>金额(必须大于 0)</summary>
        public decimal Amount { get; set; }
    }

    /// <summary>支付请求体</summary>
    public sealed record PayOrderRequest
    {
        /// <summary>订单 Id</summary>
        public int Id { get; set; }
    }

    /// <summary>取消请求体</summary>
    public sealed record CancelOrderRequest
    {
        /// <summary>订单 Id</summary>
        public int Id { get; set; }
        /// <summary>取消原因(空则记为「用户主动取消」)</summary>
        public string Reason { get; set; } = "";
    }

    #endregion
}
