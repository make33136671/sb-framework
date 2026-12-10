using Microsoft.AspNetCore.Authorization;
using SB.Framework.WebApi.Extensions;
using Microsoft.AspNetCore.Mvc;
using SB.Framework.Models;
using SB.Framework.Services;

namespace SB.Framework.WebApi.Controllers
{
    [ApiController, Authorize(Policy = AuthSchemes.JwtAdmin), Route("admin/systemsetting")]
    public class SystemSettingController : Controller
    {
        private readonly ILogger<SystemSettingController> _logger;
        private readonly SystemSettingService _systemSettingService;

        public SystemSettingController(ILogger<SystemSettingController> logger,
            SystemSettingService systemSettingService)
        {
            _logger = logger;
            _systemSettingService = systemSettingService;
        }

        /// <summary>
        /// 获取系统设置列表
        /// </summary>
        /// <param name="key">搜索关键词</param>
        /// <param name="field">排序字段</param>
        /// <param name="order">排序</param>
        /// <param name="page">页码</param>
        /// <param name="pageSize">单页系统设置数量</param>
        /// <returns>系统设置分页对象</returns>
        [HttpGet("list")]
        public PagedResult<object> List(string key = "", string name = "", string field = "", string order = "", int page = 1, int pageSize = 10)
        {
            return _systemSettingService.GetList(key, name, field, order, page, pageSize);
        }

        /// <summary>
        /// 系统设置列表
        /// </summary>

        [HttpGet(Name = "SystemSettingCategoryWithSettingList")]
        public PagedResult<object> GetCategoryWithSettingList(int? categoryId = null, string field = "", string order = "", int page = 1, int pageSize = 10)
        {
            return _systemSettingService.GetCategoryWithSettingList(categoryId, field, order, page, pageSize);
        }

        /// <summary>
        /// 查询系统设置
        /// </summary>
        [HttpGet(Name = "SystemSettingQuerySystemSetting")]
        public PagedResult<object> QuerySystemSetting(string key) => _systemSettingService.QuerySystemSetting(key);

        /// <summary>
        /// 按 Key 精确查询单个系统设置项（前端按 key 取配置值用）
        /// </summary>
        [HttpGet("getbykey")]
        public SystemSetting GetByKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) throw ApiException.Validation("key 不能为空");
            var setting = _systemSettingService.Select.Where(c => c.Key == key.Trim()).First();
            if (setting == null) throw ApiException.NotFound("设置不存在");
            // 恢复：旧实现 Result.Success(setting) 的数据被机械转换丢成 Void，这里恢复返回该设置项
            return setting;
        }

        /// <summary>
        /// 添加系统设置
        /// </summary>
        [HttpPost(Name = "SystemSettingAdd")]
        public SystemSetting Add([FromBody] SystemSetting systemSetting)
        {
            return _systemSettingService.Create(systemSetting);
        }

        /// <summary>
        /// 更新系统设置，返回保存后的设置项
        /// </summary>
        [HttpPost("edit")]
        public SystemSetting Edit([FromBody] SystemSetting systemSetting)
        {
            return _systemSettingService.Edit(systemSetting);
        }

        /// <summary>
        /// 批量保存系统设置，返回保存后的设置项列表。
        /// 请求体是真正的 JSON 数组：<c>{ "settings": [ { ... }, { ... } ] }</c>。
        /// </summary>
        [HttpPost(Name = "SystemSettingSaveList")]
        public List<SystemSetting> SaveList([FromBody] SaveSystemSettingListRequest request)
        {
            if (request.Settings == null || request.Settings.Count == 0)
                throw ApiException.Validation("数据内容为空,保存失败!");

            // 枚举已在模型绑定时由全局 JsonStringEnumConverter 处理（兼容字符串与数字两种写法），
            // 这里不再二次反序列化，避免「把 JSON 文本再塞进 JSON」的老结构。
            return _systemSettingService.SaveList(request.Settings);
        }

        /// <summary>
        /// 删除系统设置（纯命令，无响应体）
        /// </summary>
        [HttpPost(Name = "SystemSettingDel")]
        public void Del([FromQuery] int id)
        {
            _systemSettingService.Del(id);
        }

        /// <summary>
        /// 系统设置详细信息
        /// </summary>
        [HttpGet(Name = "SystemSettingDetail")]
        public SystemSetting Detail(int id)
        {
            return _systemSettingService.Detail(id);
        }

        /// <summary>批量保存系统设置的请求体</summary>
        public sealed record SaveSystemSettingListRequest
        {
            /// <summary>要保存的设置项列表（整行回传）</summary>
            public List<SystemSetting> Settings { get; set; } = new();
        }
    }

    /// <summary>
    /// 宽松字符串转换器：允许 JSON number/boolean 反序列化为 string 字段
    /// </summary>
    public class LenientStringConverter : System.Text.Json.Serialization.JsonConverter<string>
    {
        public override string? Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options)
        {
            return reader.TokenType switch
            {
                System.Text.Json.JsonTokenType.String => reader.GetString(),
                System.Text.Json.JsonTokenType.Number => reader.TryGetInt64(out var l) ? l.ToString() : reader.GetDouble().ToString(),
                System.Text.Json.JsonTokenType.True => "true",
                System.Text.Json.JsonTokenType.False => "false",
                System.Text.Json.JsonTokenType.Null => null,
                _ => null,
            };
        }

        public override void Write(System.Text.Json.Utf8JsonWriter writer, string value, System.Text.Json.JsonSerializerOptions options)
            => writer.WriteStringValue(value);
    }
}