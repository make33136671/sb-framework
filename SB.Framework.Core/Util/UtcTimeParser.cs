using System.Globalization;

namespace SB.Framework.Core.Util
{
    /// <summary>
    /// 传输层时间契约的核心解析/规范化逻辑（无 Web 依赖，Core 层可复用）。
    ///
    /// 约定：**传输层只认 UTC，存储层只存 UTC，展示层按用户时区格式化。**
    ///   · 带 Z 或显式偏移（+08:00）→ 按该偏移换算为 UTC（不依赖服务器时区）
    ///   · 裸串 "2026-12-12 15:00:00"  → 按 UTC 解释（历史兼容）
    ///   · 无法解析 → null
    ///
    /// Web 层（JsonConverter / ModelBinder）在 SB.Framework.WebApi.Extensions.UtcTimeConventions 中包装本类。
    /// </summary>
    public static class UtcTimeParser
    {
        /// <summary>
        /// 解析任意形态的时间串并规范化为 UTC（Kind=Utc）。失败返回 null。
        /// </summary>
        /// <param name="text">时间串</param>
        /// <param name="onRawParsed">裸串（无时区）被按 UTC 解释时的回调，用于记警告日志</param>
        public static DateTime? ParseToUtc(string? text, Action<string>? onRawParsed = null)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;

            if (!DateTime.TryParse(text, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var dt))
            {
                if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                    return null;
            }

            return NormalizeToUtc(dt, text, onRawParsed);
        }

        /// <summary>
        /// 把一个 DateTime 规范化为 Kind=Utc 的绝对时刻。
        ///
        /// ⚠️ 本方法**不得依赖服务器时区**（TZ / 进程时区）：
        ///   Utc          → 原样
        ///   Local        → 视为「数值已是 UTC」原样保留（**不**调用 ToUniversalTime()，
        ///                  因为那会按服务器本地时区再偏移一次，属历史 bug 来源）
        ///   Unspecified  → 视为 UTC（timestamptz 读出为 Utc；旧库裸值约定即 UTC 数值）
        /// </summary>
        public static DateTime NormalizeToUtc(DateTime dt, string? rawText = null, Action<string>? onRawParsed = null)
        {
            switch (dt.Kind)
            {
                case DateTimeKind.Utc:
                    return dt;
                case DateTimeKind.Local:
                    // 不转：ToUniversalTime() 依赖服务器时区，会让「同一数据不同机器结果不同」。
                    return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
                default:
                    if (rawText != null) onRawParsed?.Invoke(rawText);
                    return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
            }
        }

        /// <summary>
        /// 把 DateTime 格式化为带 Z 的 ISO8601（传输层统一出参格式）。
        /// </summary>
        public static string ToIso8601Utc(DateTime value)
        {
            var utc = NormalizeToUtc(value);
            return utc.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);
        }
    }
}
