using System.Text.Json.Serialization;

namespace SB.Framework.Models;

/// <summary>
/// 统一分页结果（强类型，取代旧的 <c>Result.Page(items, total)</c> 匿名对象）。
///
/// 响应体是<b>裸 DTO</b>（不再套 <c>{code,message,data}</c> 信封），字段：
/// <code>
/// { "items": [...], "total": 128, "page": 1, "pageSize": 20, "nextCursor": null }
/// </code>
/// 列表接口的返回类型一律写 <c>PagedResult&lt;T&gt;</c>，AI 与前端都能拿到确切结构。
/// </summary>
/// <typeparam name="T">列表项类型</typeparam>
public class PagedResult<T>
{
    /// <summary>当前页数据</summary>
    public List<T> Items { get; set; } = new();

    /// <summary>总条数</summary>
    public long Total { get; set; }

    /// <summary>当前页码（从 1 开始）</summary>
    public int Page { get; set; } = 1;

    /// <summary>每页条数</summary>
    public int PageSize { get; set; } = 20;

    /// <summary>游标分页的下页游标（仅游标分页模式返回，页码分页时为 null，序列化时省略）</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NextCursor { get; set; }

    public PagedResult() { }

    public PagedResult(List<T> items, long total, int page = 1, int pageSize = 20)
    {
        Items = items;
        Total = total;
        Page = page;
        PageSize = pageSize;
    }

    /// <summary>从任意集合构造（自动统计 total）</summary>
    public static PagedResult<T> From(IEnumerable<T> items, long total, int page = 1, int pageSize = 20)
        => new(items as List<T> ?? items.ToList(), total, page, pageSize);

    /// <summary>游标分页构造</summary>
    public static PagedResult<T> FromCursor(IEnumerable<T> items, string? nextCursor)
        => new() { Items = items.ToList(), Total = -1, NextCursor = nextCursor };
}

/// <summary>
/// 简单的「列表 + 总数」结构，用于不分页但要总数的下拉/树接口。
/// 分页请用 <see cref="PagedResult{T}"/>。
/// </summary>
/// <typeparam name="T">列表项类型</typeparam>
public class ListResult<T>
{
    public List<T> Items { get; set; } = new();

    /// <summary>总条数；无意义的场景为 -1（序列化时保留，便于前端统一处理）</summary>
    public long Total { get; set; } = -1;

    public ListResult() { }

    public ListResult(IEnumerable<T> items, long total = -1)
    {
        Items = items.ToList();
        Total = total;
    }

    public static ListResult<T> From(IEnumerable<T> items, long total = -1) => new(items, total);
}
