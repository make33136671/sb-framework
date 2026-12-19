using SB.Framework.Core.Attribute;
using SB.Framework.Core.Util;
using SB.Framework.Models;

namespace SB.Framework.Services
{
    [AutoDependencyInjection]
    public class DashboardService
    {
        private readonly IFreeSql _fsql;

        public DashboardService(IFreeSql fsql)
        {
            _fsql = fsql;
        }

        /// <summary>
        /// 「项目时区的今天零点」对应的 UTC 时刻（Kind=Utc）。
        ///
        /// 背景：时间列一律存 UTC（timestamptz），而「今天/昨天」这类业务口径是
        /// **按项目时区（appsettings:TimeZone）** 定义的。所以比较前先把
        /// 「项目时区零点」换算成 UTC，再拿去和 UTC 列比较，否则会差出时区偏移。
        /// </summary>
        private static DateTime TodayStartUtc => AppTime.ToUtc(AppTime.Today);

        /// <summary>
        /// 项目时区下「某天零点」对应的 UTC 时刻。offsetDays=0 今天，-1 昨天。
        /// </summary>
        private static DateTime DayStartUtc(int offsetDays)
            => AppTime.ToUtc(AppTime.Today.AddDays(offsetDays));

        /// <summary>
        /// 把 UTC 时刻映射成「项目时区的日期」（用于按天分桶的 key）。
        /// 入参来自数据库的 UTC 列；统一成 Kind=Utc 后换算到项目时区取日期。
        /// </summary>
        private static DateTime ProjectDay(DateTime utc)
        {
            var utcNormalized = utc.Kind == DateTimeKind.Utc
                ? utc
                : DateTime.SpecifyKind(utc, DateTimeKind.Utc);
            return AppTime.ToLocal(utcNormalized).Date;
        }

        /// <summary>
        /// 获取仪表盘概览数据
        /// </summary>
        public virtual object GetOverview()
        {
            // 「今天/昨天」按项目时区口径定义 → 换算成 UTC 再和 UTC 列比较
            var today = TodayStartUtc;
            var yesterday = DayStartUtc(-1);

            // 会员统计
            var totalMembers = _fsql.Select<Member>().Count();
            var todayNewMembers = _fsql.Select<Member>().Where(m => m.CreatedTime >= today).Count();
            var yesterdayNewMembers = _fsql.Select<Member>()
                .Where(m => m.CreatedTime >= yesterday && m.CreatedTime < today).Count();

            // 今日登录（去重）
            var todayLogins = _fsql.Select<LoginLog>()
                .Where(l => l.CreateTime >= today && l.UserType == 0 && l.Status == 0)
                .Distinct()
                .ToList(l => l.UserId)
                .Count;
            var yesterdayLogins = _fsql.Select<LoginLog>()
                .Where(l => l.CreateTime >= yesterday && l.CreateTime < today && l.UserType == 0 && l.Status == 0)
                .Distinct()
                .ToList(l => l.UserId)
                .Count;

            // 封禁会员
            var bannedCount = _fsql.Select<Member>().Where(m => m.Status == UserStatus.Banned).Count();

            return new
            {
                totalMembers,
                todayNewMembers,
                yesterdayNewMembers,
                todayLogins,
                yesterdayLogins,
                bannedCount,
            };
        }

        /// <summary>
        /// 获取最近N天的会员注册趋势
        /// </summary>
        public virtual object GetMemberTrend(int days = 30)
        {
            if (days < 1) days = 30;
            if (days > 365) days = 365;

            var startDate = DayStartUtc(-(days - 1));

            var rawData = _fsql.Select<Member>()
                .Where(m => m.CreatedTime >= startDate)
                .ToList(m => new { m.CreatedTime });

            var grouped = rawData
                .GroupBy(m => ProjectDay(m.CreatedTime))
                .ToDictionary(g => g.Key, g => g.Count());

            var labels = new List<string>();
            var values = new List<int>();
            var lastDay = AppTime.Today;
            for (var d = AppTime.Today.AddDays(-(days - 1)); d <= lastDay; d = d.AddDays(1))
            {
                labels.Add(d.ToString("MM-dd"));
                values.Add(grouped.ContainsKey(d.Date) ? grouped[d.Date] : 0);
            }

            return new { labels, values };
        }

        /// <summary>
        /// 获取会员状态分布（饼图用）
        /// </summary>
        public virtual object GetMemberDistribution()
        {
            var total = _fsql.Select<Member>().Count();
            var active = _fsql.Select<Member>().Where(m => m.Status == UserStatus.Active).Count();
            var banned = _fsql.Select<Member>().Where(m => m.Status == UserStatus.Banned).Count();

            return new
            {
                status = new[] {
                    new { name = "正常", value = active },
                    new { name = "封禁", value = banned },
                },
            };
        }

        /// <summary>
        /// 最近登录日志
        /// </summary>
        public virtual object GetRecentLogins(int limit = 10)
        {
            var logs = _fsql.Select<LoginLog>()
                .OrderByDescending(l => l.CreateTime)
                .Take(limit)
                .ToList(l => new
                {
                    l.Username,
                    l.UserType,
                    l.IpAddress,
                    l.Status,
                    l.CreateTime,
                });

            return logs;
        }

        /// <summary>
        /// 最近注册的会员
        /// </summary>
        public virtual object GetRecentMembers(int limit = 10)
        {
            var members = _fsql.Select<Member>()
                .OrderByDescending(m => m.CreatedTime)
                .Take(limit)
                .ToList(m => new
                {
                    m.Id,
                    m.Username,
                    m.Name,
                    m.Avatar,
                    m.Status,
                    m.CreatedTime,
                });

            return members;
        }

        /// <summary>
        /// 最近7天每天登录人数趋势
        /// </summary>
        public virtual object GetLoginTrend(int days = 7)
        {
            if (days < 1) days = 7;
            if (days > 90) days = 90;

            var startDate = DayStartUtc(-(days - 1));

            var rawData = _fsql.Select<LoginLog>()
                .Where(l => l.CreateTime >= startDate && l.UserType == 0 && l.Status == 0)
                .ToList(l => new { l.UserId, l.CreateTime });

            var grouped = rawData
                .GroupBy(l => ProjectDay(l.CreateTime))
                .ToDictionary(g => g.Key, g => g.Select(x => x.UserId).Distinct().Count());

            var labels = new List<string>();
            var values = new List<int>();
            var lastDay = AppTime.Today;
            for (var d = AppTime.Today.AddDays(-(days - 1)); d <= lastDay; d = d.AddDays(1))
            {
                labels.Add(d.ToString("MM-dd"));
                values.Add(grouped.ContainsKey(d.Date) ? grouped[d.Date] : 0);
            }

            return new { labels, values };
        }
    }
}
