using FreeSql;
using Microsoft.Extensions.Logging;
using SB.Framework.Models;
using System.Linq.Expressions;

namespace SB.Framework.Core
{
    /// <summary>
    /// 通用 CRUD 基类 — 提供 Detail、Del、排序和分页的默认实现。
    ///
    /// 失败一律 <c>throw ApiException</c>（不再返回 <c>Result.Fail</c>）；
    /// 成功直接返回类型化值，列表统一 <see cref="PagedResult{T}"/>。
    /// </summary>
    public class BaseCrudService<T> : BaseRepository<T> where T : class, IEntity
    {
        protected readonly ILogger _logger;

        public BaseCrudService(IFreeSql fsql, ILogger logger) : base(fsql)
        {
            _logger = logger;
        }

        /// <summary>
        /// 通用详情查询 — 子类可 override 添加 Include()
        /// </summary>
        public virtual T Detail(int id)
        {
            T entity = Select.Where(c => c.Id == id).First();

            if (entity == null)
                throw ApiException.NotFound("数据不存在，请确认操作是否正确");

            return entity;
        }

        /// <summary>
        /// 通用删除 — 自动检测 ISoftDelete 走软删除，否则硬删除
        /// </summary>
        public virtual void Del(int id)
        {
            T entity = Select.Where(c => c.Id == id).First();

            if (entity == null)
                throw ApiException.NotFound("数据不存在，删除失败");

            if (entity is ISoftDelete softDelete)
            {
                softDelete.IsDeleted = true;
                int count = Update(entity);

                if (count <= 0)
                    throw new ApiException(ApiCodes.InternalError, "删除失败", 500, innerException: null);
            }
            else
            {
                int count = Delete(c => c.Id == id);
                if (count <= 0)
                    throw new ApiException(ApiCodes.InternalError, "删除失败", 500);
            }
        }

        /// <summary>
        /// 排序助手 — 空字段默认 Id DESC
        /// </summary>
        protected virtual ISelect<T> ApplySorting(ISelect<T> query, string field, string order)
        {
            if (string.IsNullOrEmpty(field))
            {
                return query.OrderByDescending(c => c.Id);
            }

            return query.OrderByPropertyName(field, order == "ascend");
        }

        /// <summary>
        /// 分页助手 — 全量返回（方法名刻意不叫 PagedResult：避免在子类里遮蔽同名的 PagedResult<T> 类型）
        /// 注意：方法名不能与类型名 PagedResult<T> 相同，否则子类里 `PagedResult<X>.From()` 会解析到方法（CS0119）。
        /// </summary>
        protected virtual PagedResult<T> ToPaged(ISelect<T> query, int page, int pageSize)
        {
            var data = query.Count(out long dataCount).Page(page, pageSize).ToList();
            return new PagedResult<T>(data, dataCount, page, pageSize);
        }

        /// <summary>
        /// 分页助手 — 带投影
        /// </summary>
        protected virtual PagedResult<TDto> ToPaged<TDto>(ISelect<T> query, int page, int pageSize,
            Expression<Func<T, TDto>> selector)
        {
            var data = query.Count(out long dataCount).Page(page, pageSize).ToList(selector);
            return new PagedResult<TDto>(data, dataCount, page, pageSize);
        }
    }
}
