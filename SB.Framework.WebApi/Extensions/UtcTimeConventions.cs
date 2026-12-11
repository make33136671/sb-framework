using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Logging;
using SB.Framework.Core.Util;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SB.Framework.WebApi.Extensions
{
    /// <summary>
    /// 全局时间契约 —— 「传输层只认 UTC，存储层只存 UTC，展示层按用户时区格式化」。
    ///
    /// 背景（跨时区多地区部署：中国 UTC+8 + 东南亚 UTC+7）：
    ///   1) 出：FreeSql 从 PostgreSQL 的 timestamp without time zone 读出的 DateTime 是
    ///      Kind=Unspecified，System.Text.Json 默认序列化成裸串 "2026-12-12T10:00:00"（无 Z），
    ///      前端 new Date() 会按浏览器本地时区解析 —— 北京/金边看到的时刻各自错位。
    ///   2) 进：前端历史上有大量 dayjs().format('YYYY-MM-DD HH:mm') 的裸串提交，
    ///      DateTime.Parse 会给出 Kind=Unspecified，写库时又被当成 UTC 数值原样存，
    ///      于是「同一时刻」被记成两个不同的值。
    ///
    /// 核心解析逻辑在 <see cref="UtcTimeParser"/>（Core 层，供业务项目复用）；
    /// 本文件提供 Web 层的两个收口：
    ///   · <see cref="UtcDateTimeJsonConverter"/> —— JSON 请求/响应（[FromBody] / 返回值）
    ///   · <see cref="UtcDateTimeModelBinder"/>    —— 表单/查询串（[FromForm] urlencoded / [FromQuery]）
    /// </summary>
    public static class UtcTimeConventions
    {
        private static readonly Action<string>? Noop = null;

        /// <summary>
        /// 解析任意形态的时间串并规范化为 UTC（Kind=Utc）。失败返回 null。
        /// </summary>
        public static DateTime? ParseToUtc(string? text, ILogger? logger = null)
        {
            return UtcTimeParser.ParseToUtc(text, logger == null
                ? Noop
                : raw => logger.LogWarning(
                    "收到无时区的裸时间串（已按 UTC 解释，建议前端改传 ISO8601 带 Z）: {Raw}", raw));
        }

        /// <summary>
        /// 规范化为 Kind=Utc。
        /// </summary>
        public static DateTime NormalizeToUtc(DateTime dt, string? rawText = null, ILogger? logger = null)
        {
            return UtcTimeParser.NormalizeToUtc(dt, rawText, logger == null
                ? Noop
                : raw => logger.LogWarning(
                    "收到无时区的裸时间串（已按 UTC 解释，建议前端改传 ISO8601 带 Z）: {Raw}", raw));
        }
    }

    /// <summary>
    /// 全局 DateTime JSON 转换器：出带 Z 的 ISO8601，进规范化到 Kind=Utc。
    /// </summary>
    public sealed class UtcDateTimeJsonConverter : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var text = reader.GetString();
            var utc = UtcTimeConventions.ParseToUtc(text);
            if (utc == null)
                throw new JsonException($"无法解析为时间: {text}");
            return utc.Value;
        }

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
        {
            writer.WriteStringValue(UtcTimeParser.ToIso8601Utc(value));
        }
    }

    /// <summary>
    /// 可空 DateTime 的 JSON 转换器（null 透传）。
    /// </summary>
    public sealed class NullableUtcDateTimeJsonConverter : JsonConverter<DateTime?>
    {
        public override DateTime? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null) return null;
            var text = reader.GetString();
            return UtcTimeConventions.ParseToUtc(text);
        }

        public override void Write(Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options)
        {
            if (value == null)
            {
                writer.WriteNullValue();
                return;
            }
            writer.WriteStringValue(UtcTimeParser.ToIso8601Utc(value.Value));
        }
    }

    /// <summary>
    /// 全局 DateTime 模型绑定器 —— 覆盖 [FromForm] urlencoded / [FromQuery] 等
    /// 不走 System.Text.Json 的入口（默认 DateTime.Parse 会给出 Kind=Local/Unspecified）。
    /// </summary>
    public sealed class UtcDateTimeModelBinder : IModelBinder
    {
        public Task BindModelAsync(ModelBindingContext bindingContext)
        {
            var valueResult = bindingContext.ValueProvider.GetValue(bindingContext.ModelName);
            if (valueResult == ValueProviderResult.None) return Task.CompletedTask;

            bindingContext.ModelState.SetModelValue(bindingContext.ModelName, valueResult);

            var raw = valueResult.FirstValue;
            if (string.IsNullOrWhiteSpace(raw))
            {
                if (bindingContext.ModelType == typeof(DateTime))
                    bindingContext.ModelState.TryAddModelError(bindingContext.ModelName, "时间不能为空");
                bindingContext.Result = ModelBindingResult.Success(null);
                return Task.CompletedTask;
            }

            var utc = UtcTimeConventions.ParseToUtc(raw);
            if (utc == null)
            {
                bindingContext.ModelState.TryAddModelError(bindingContext.ModelName, $"时间格式无法解析: {raw}");
                return Task.CompletedTask;
            }

            bindingContext.Result = ModelBindingResult.Success(utc.Value);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// DateTime? 的模型绑定器。
    /// </summary>
    public sealed class NullableUtcDateTimeModelBinder : IModelBinder
    {
        public Task BindModelAsync(ModelBindingContext bindingContext)
        {
            var valueResult = bindingContext.ValueProvider.GetValue(bindingContext.ModelName);
            if (valueResult == ValueProviderResult.None)
            {
                bindingContext.Result = ModelBindingResult.Success(null);
                return Task.CompletedTask;
            }

            bindingContext.ModelState.SetModelValue(bindingContext.ModelName, valueResult);

            var raw = valueResult.FirstValue;
            if (string.IsNullOrWhiteSpace(raw))
            {
                bindingContext.Result = ModelBindingResult.Success(null);
                return Task.CompletedTask;
            }

            var utc = UtcTimeConventions.ParseToUtc(raw);
            if (utc == null)
            {
                bindingContext.ModelState.TryAddModelError(bindingContext.ModelName, $"时间格式无法解析: {raw}");
                return Task.CompletedTask;
            }

            bindingContext.Result = ModelBindingResult.Success(utc.Value);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// 模型绑定器提供者：为 DateTime / DateTime? 挂上 UTC 规范化绑定器。
    /// </summary>
    public sealed class UtcDateTimeModelBinderProvider : IModelBinderProvider
    {
        public IModelBinder? GetBinder(ModelBinderProviderContext context)
        {
            var type = context.Metadata.ModelType;
            if (type == typeof(DateTime)) return new UtcDateTimeModelBinder();
            if (type == typeof(DateTime?)) return new NullableUtcDateTimeModelBinder();
            return null;
        }
    }
}
