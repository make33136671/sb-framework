// SB.Core/Util/AppTime.cs
namespace SB.Framework.Core.Util
{
    /// <summary>
    /// 项目级时间工具类，替代 DateTime.Now/Today/UtcNow。
    ///
    /// 【时间契约：全链路 UTC】
    ///   · 存储层：数据库一律存 UTC（列类型 timestamp with time zone）。
    ///   · 传输层：API 出参一律带 Z 的 ISO8601（见 UtcTimeConventions）。
    ///   · 展示层：前端按用户时区格式化（前端 utils/time.ts + utils/timezone.ts）。
    ///
    /// 因此：**AppTime.Now == UtcNow**。需要「项目时区墙上时间」的地方（如报表按天分桶、
    /// 日志目录命名）必须显式调用 <see cref="NowInProjectZone"/>，不要用 Now。
    /// 这样写库时不会因为「项目时区」的配置而悄悄产生 +8 偏移。
    ///
    /// 依赖：服务器时区（TZ）不参与任何计算。AppTime 的时区信息只来自 appsettings.json
    /// 的 TimeZone 配置，且只用于「项目时区口径」这类显式场景。
    /// </summary>
    public static class AppTime
    {
        private static TimeZoneInfo _zone = TimeZoneInfo.Utc;

        /// <summary>
        /// 启动时初始化项目时区（从 appsettings.json 读取 TimeZone）
        /// </summary>
        public static void Initialize(string? timeZoneId)
        {
            if (!string.IsNullOrEmpty(timeZoneId))
                _zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }

        /// <summary>当前项目时区信息</summary>
        public static TimeZoneInfo Zone => _zone;

        #pragma warning disable SB0001
        /// <summary>当前 UTC 时间（存库、传输、比较统一用这个）</summary>
        public static DateTime UtcNow => DateTime.UtcNow;
        #pragma warning restore SB0001

        /// <summary>
        /// 当前时间 —— **统一 UTC**（Kind=Utc）。
        /// 与 UtcNow 等价：全链路只认 UTC，避免把项目时区的墙上时间写进库。
        /// 需要项目时区墙上时间请显式用 <see cref="NowInProjectZone"/>。
        /// </summary>
        public static DateTime Now => UtcNow;

        /// <summary>
        /// 当前项目时区（appsettings:TimeZone）的墙上时间，Kind=Unspecified。
        /// **仅用于展示/命名/报表口径**，不要写进数据库，也不要参与时间比较。
        /// </summary>
        public static DateTime NowInProjectZone => TimeZoneInfo.ConvertTimeFromUtc(UtcNow, _zone);

        /// <summary>项目时区的今天零点（Kind=Unspecified）</summary>
        public static DateTime Today => NowInProjectZone.Date;

        /// <summary>UTC → 项目时区（仅供展示/命名）</summary>
        public static DateTime ToLocal(DateTime utc)
            => TimeZoneInfo.ConvertTimeFromUtc(utc, _zone);

        /// <summary>项目时区 → UTC</summary>
        public static DateTime ToUtc(DateTime local)
            => TimeZoneInfo.ConvertTimeToUtc(
                DateTime.SpecifyKind(local, DateTimeKind.Unspecified), _zone);

        /// <summary>UTC DateTime → Unix 时间戳（秒）</summary>
        public static long ToTimestamp(DateTime utc)
            => new DateTimeOffset(utc, TimeSpan.Zero).ToUnixTimeSeconds();

        /// <summary>UTC DateTime → Unix 时间戳（毫秒）</summary>
        public static long ToTimestampMs(DateTime utc)
            => new DateTimeOffset(utc, TimeSpan.Zero).ToUnixTimeMilliseconds();

        /// <summary>Unix 时间戳（秒）→ UTC DateTime</summary>
        public static DateTime FromTimestamp(long timestamp)
            => DateTimeOffset.FromUnixTimeSeconds(timestamp).UtcDateTime;

        /// <summary>Unix 时间戳（毫秒）→ UTC DateTime</summary>
        public static DateTime FromTimestampMs(long timestampMs)
            => DateTimeOffset.FromUnixTimeMilliseconds(timestampMs).UtcDateTime;
    }
}
