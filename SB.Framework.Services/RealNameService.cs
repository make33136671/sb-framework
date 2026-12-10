using FreeSql;
using Microsoft.Extensions.Logging;
using SB.Framework.Core.Attribute;
using SB.Framework.Core.Util;
using SB.Framework.Models;
using SB.Framework.Core;
using PagedType = SB.Framework.Models.PagedResult<object>; // 基类有同名方法 PagedResult(...)，避免 CS0119 歧义

namespace SB.Framework.Services
{
    [AutoDependencyInjection]
    public class RealNameService : BaseCrudService<MemberRealName>
    {
        IFreeSql _fsql;

        public RealNameService(IFreeSql fsql, ILogger<RealNameService> logger) : base(fsql, logger)
        {
            _fsql = fsql;
        }

        public virtual PagedType GetList(RealNameStatus? status = null, string? keyword = null,
            string field = "", string order = "", int page = 1, int pageSize = 20)
        {
            var query = Select;
            query = query.WhereIf(status.HasValue, c => c.Status == status!.Value);

            if (!string.IsNullOrEmpty(keyword))
            {
                var memberIds = _fsql.Select<Member>()
                    .Where(m => m.Username.Contains(keyword) || m.Name.Contains(keyword))
                    .ToList(m => m.Id);
                if (memberIds.Count > 0)
                    query = query.Where(c => memberIds.Contains(c.MemberId));
                else
                    query = query.Where(c => c.RealName.Contains(keyword) || c.IdNumber.Contains(keyword));
            }

            query = ApplySorting(query, field, order);

            var records = query.Count(out long dataCount).Page(page, pageSize).ToList();
            if (records.Count == 0)
                return PagedType.From(new List<object>(), dataCount);

            var memberIdList = records.Select(r => r.MemberId).Distinct().ToList();
            var memberMap = _fsql.Select<Member>()
                .Where(m => memberIdList.Contains(m.Id))
                .ToList(m => new { m.Id, m.Username, m.Name })
                .ToDictionary(m => m.Id);

            var data = records.Select(r => new
            {
                r.Id,
                r.MemberId,
                MemberUsername = memberMap.ContainsKey(r.MemberId) ? memberMap[r.MemberId].Username : null,
                MemberName = memberMap.ContainsKey(r.MemberId) ? memberMap[r.MemberId].Name : null,
                r.RealName,
                r.IdNumber,
                r.IdFrontImage,
                r.IdBackImage,
                Status = (int)r.Status,
                r.RejectReason,
                r.SubmitTime,
                r.ReviewTime,
            }).ToList();

            return PagedType.From(data, dataCount);
        }

        public virtual void Approve(int id, int reviewedBy)
        {
            var record = Select.Where(c => c.Id == id).First();
            if (record == null)
                throw ApiException.BusinessRule("记录不存在");
            if (record.Status != RealNameStatus.Reviewing)
                throw ApiException.BusinessRule("该记录不在审核中状态");

            record.Status = RealNameStatus.Verified;
            record.ReviewTime = AppTime.Now;
            record.ReviewedBy = reviewedBy;
            Update(record);

            _fsql.Update<Member>()
                .Where(m => m.Id == record.MemberId)
                .Set(m => m.RealNameStatus, RealNameStatus.Verified)
                .ExecuteAffrows();
        }

        public virtual void Reject(int id, int reviewedBy, string? reason = null)
        {
            var record = Select.Where(c => c.Id == id).First();
            if (record == null)
                throw ApiException.BusinessRule("记录不存在");
            if (record.Status != RealNameStatus.Reviewing)
                throw ApiException.BusinessRule("该记录不在审核中状态");

            record.Status = RealNameStatus.Rejected;
            record.RejectReason = reason;
            record.ReviewTime = AppTime.Now;
            record.ReviewedBy = reviewedBy;
            Update(record);

            _fsql.Update<Member>()
                .Where(m => m.Id == record.MemberId)
                .Set(m => m.RealNameStatus, RealNameStatus.Rejected)
                .ExecuteAffrows();
        }
    }
}
