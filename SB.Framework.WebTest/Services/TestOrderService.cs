using FreeSql;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using SB.Framework.Core;
using SB.Framework.Core.Attribute;
using SB.Framework.Core.Util;
using SB.Framework.Models;
using SB.Framework.Services;
using SB.Framework.WebTest;

namespace SB.Framework.WebTest.Services;

/// <summary>
/// 模拟业务服务:测试订单。
/// 演示框架核心能力映射 ——
///   1. BaseCrudService 下沉基类(分页/软删/排序开箱即用);
///   2. ICacheService 缓存订单统计(带过期);
///   3. 业务状态机校验(真实业务场景:非法流转拒绝);
///   4. 操作人取自当前登录身份(测试台可切换匿名/JWT/API Key 三种身份)。
/// 失败一律 throw ApiException(由全局中间件映射成 ProblemDetails),成功返回类型化值。
/// </summary>
[AutoDependencyInjection]
public class TestOrderService : BaseCrudService<TestOrder>
{
    private readonly IFreeSql _db;
    private readonly ICacheService _cache;
    private readonly IHttpContextAccessor _http;

    public TestOrderService(IFreeSql fsql, ILogger<TestOrderService> logger,
        ICacheService cache, IHttpContextAccessor http) : base(fsql, logger)
    {
        _db = fsql;
        _cache = cache;
        _http = http;
    }

    /// <summary>
    /// 解析当前操作人:API Key 请求显示 key:xxx;
    /// JWT 请求需主动认证(AllowAnonymous 端点上 JwtBearer 是被动的,context.User 为空);
    /// 都没有则 anonymous。演示同一业务接口天然支持三种身份通道。
    /// </summary>
    public async Task<string> ResolveOperatorAsync()
    {
        var http = _http.HttpContext;
        if (http == null) return "anonymous";
        if (http.Items.TryGetValue(SB.Feature.AccessToken.Services.ApiKeyContext.HttpItemKey,
                out var ctx) && ctx is SB.Feature.AccessToken.Services.IApiKeyContext key)
            return key.OperatorTag;
        var auth = await http.AuthenticateAsync("JwtAdmin");
        if (auth.Succeeded)
            return auth.Principal.FindFirst("Username")?.Value ?? "anonymous";
        return "anonymous";
    }

    /// <summary>下单:生成单号 + 落库 + 失效统计缓存,成功返回新建订单详情</summary>
    public virtual async Task<TestOrder> CreateOrderAsync(string productName, decimal amount)
    {
        if (string.IsNullOrWhiteSpace(productName)) throw ApiException.BusinessRule("商品名不能为空");
        if (amount <= 0) throw ApiException.BusinessRule("金额必须大于 0(演示参数校验)");

        var operatorTag = await ResolveOperatorAsync();
        var order = new TestOrder
        {
            OrderNo = $"WT{AppTime.Now:yyyyMMddHHmmss}{Random.Shared.Next(100, 999)}",
            ProductName = productName.Trim(),
            Amount = amount,
            Status = TestOrderStatus.Pending,
            CreatedBy = operatorTag,
            CreatedAt = AppTime.UtcNow,
        };
        var id = (int)_db.Insert(order).ExecuteIdentity();
        _cache.Remove(StatsCacheKey);
        return Detail(id);
    }

    /// <summary>支付:Pending → Paid(演示业务状态机:非法流转拒绝)</summary>
    /// <remarks>成功返回支付后的订单 + 实际操作人(原 Result.Success 的文案信息改由 Operator 字段承载)</remarks>
    public virtual async Task<OrderActionResult> PayAsync(int id)
    {
        var order = _db.Select<TestOrder>().Where(o => o.Id == id).First();
        if (order == null) throw ApiException.BusinessRule($"订单 {id} 不存在(或已被软删)");
        if (order.Status != TestOrderStatus.Pending)
            throw ApiException.BusinessRule($"状态机校验拒绝:当前 {order.Status},只有 Pending 可支付");
        order.Status = TestOrderStatus.Paid;
        order.PaidAt = AppTime.UtcNow;
        _db.Update<TestOrder>().SetSource(order).ExecuteAffrows();
        _cache.Remove(StatsCacheKey);
        return new OrderActionResult { Order = order, Operator = await ResolveOperatorAsync(), Action = "pay" };
    }

    /// <summary>用户取消:仅 Pending 可取消</summary>
    public virtual async Task<OrderActionResult> CancelAsync(int id, string reason)
    {
        var order = _db.Select<TestOrder>().Where(o => o.Id == id).First();
        if (order == null) throw ApiException.BusinessRule($"订单 {id} 不存在(或已被软删)");
        if (order.Status != TestOrderStatus.Pending)
            throw ApiException.BusinessRule($"状态机校验拒绝:当前 {order.Status},只有 Pending 可取消");
        order.Status = TestOrderStatus.Cancelled;
        order.CloseReason = string.IsNullOrWhiteSpace(reason) ? "用户主动取消" : reason;
        _db.Update<TestOrder>().SetSource(order).ExecuteAffrows();
        _cache.Remove(StatsCacheKey);
        return new OrderActionResult { Order = order, Operator = await ResolveOperatorAsync(), Action = "cancel" };
    }

    /// <summary>订单列表(BaseCrudService 排序 + 分页助手组合;支持 field/order 排序)</summary>
    public virtual PagedResult<TestOrder> List(string field = "", string order = "", int page = 1, int pageSize = 10)
        => ToPaged(ApplySorting(Select, field, order), page, pageSize);

    /// <summary>订单统计(演示缓存:5 秒过期,反复调用第 2 次起命中)</summary>
    /// <remarks>命中/未命中走同一强类型返回,是否命中由 <see cref="OrderStatsData.Cached"/> 表达。</remarks>
    public virtual OrderStatsData Stats()
    {
        var hit = _cache.Get<string>($"{StatsCacheKey}:hit");
        var cached = _cache.Get<OrderStatsData>(StatsCacheKey);
        if (cached != null)
            return new OrderStatsData
            {
                Cached = true,
                CacheWrittenAt = hit,
                GeneratedAt = cached.GeneratedAt,
                ByStatus = cached.ByStatus,
                TotalAmount = cached.TotalAmount,
            };

        var stats = _db.Select<TestOrder>()
            .GroupBy(o => o.Status)
            .ToList(g => new OrderStatusCount { Status = g.Key, Count = g.Count() });
        var writtenAt = AppTime.Now.ToString("HH:mm:ss.fff");
        var data = new OrderStatsData
        {
            Cached = false,
            CacheWrittenAt = writtenAt,
            GeneratedAt = AppTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"),
            ByStatus = stats,
            TotalAmount = _db.Select<TestOrder>().Sum(o => o.Amount),
        };
        _cache.Set(StatsCacheKey, data, TimeSpan.FromSeconds(5));
        _cache.Set($"{StatsCacheKey}:hit", writtenAt, TimeSpan.FromSeconds(5));
        return data;
    }

    public const string StatsCacheKey = "webtest:order:stats";

    /// <summary>订单状态动作(支付/取消)的返回结构:订单 + 操作人</summary>
    public sealed class OrderActionResult
    {
        /// <summary>动作名(pay / cancel)</summary>
        public string Action { get; set; } = "";
        /// <summary>当前操作人(登录用户名 / key:xxx / anonymous)</summary>
        public string Operator { get; set; } = "";
        /// <summary>动作执行后的订单</summary>
        public TestOrder Order { get; set; } = null!;
    }

    /// <summary>订单统计结果(缓存命中标记 + 状态分布 + 总金额)</summary>
    public sealed class OrderStatsData
    {
        /// <summary>本次是否命中缓存(true = 5 秒内重复调用)</summary>
        public bool Cached { get; set; }
        /// <summary>缓存写入时间标记(HH:mm:ss.fff)</summary>
        public string? CacheWrittenAt { get; set; }
        /// <summary>统计生成时间</summary>
        public string GeneratedAt { get; set; } = "";
        /// <summary>按状态分组的订单数</summary>
        public List<OrderStatusCount> ByStatus { get; set; } = new();
        /// <summary>订单总金额</summary>
        public decimal TotalAmount { get; set; }
    }

    /// <summary>单个订单状态的计数</summary>
    public sealed class OrderStatusCount
    {
        /// <summary>订单状态</summary>
        public TestOrderStatus Status { get; set; }
        /// <summary>该状态订单数</summary>
        public int Count { get; set; }
    }
}
