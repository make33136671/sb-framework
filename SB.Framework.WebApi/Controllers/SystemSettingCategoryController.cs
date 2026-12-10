using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using SB.Framework.WebApi.Extensions;
using Microsoft.Extensions.Logging;
using SB.Framework.Models;
using SB.Framework.Services;

namespace SB.Framework.WebApi.Controllers
{
    [ApiController, Authorize(AuthenticationSchemes = AuthSchemes.JwtAdmin), Route("[controller]/[action]")]
    public class SystemSettingCategoryController : Controller
    {
        private readonly ILogger<SystemSettingCategoryController> _logger;
        private readonly SystemSettingCategoryService _systemSettingCategoryService;

        public SystemSettingCategoryController(ILogger<SystemSettingCategoryController> logger,
            SystemSettingCategoryService systemSettingCategoryService)
        {
            _logger = logger;
            _systemSettingCategoryService = systemSettingCategoryService;
        }

        #region CURD
        /// <summary>
        /// 设置分类列表
        /// </summary>
        [HttpGet]
        public PagedResult<SystemSettingCategory> List(string key = "", string name = "", string field = "", string order = "", int page = 1, int pageSize = 10)
        {
            return _systemSettingCategoryService.GetList(key, name, field, order, page, pageSize);
        }

        /// <summary>
        /// 查询设置分类
        /// </summary>
        [HttpGet]
        public PagedResult<object> QuerySystemSettingCategory(string key) => _systemSettingCategoryService.QuerySystemSettingCategory(key);

        /// <summary>
        /// 添加设置分类
        /// </summary>
        [HttpPost]
        public SystemSettingCategory Add([FromBody] SystemSettingCategory systemSettingCategory)
        {
            return _systemSettingCategoryService.Create(systemSettingCategory);
        }

        /// <summary>
        /// 更新设置分类
        /// </summary>
        [HttpPost]
        public SystemSettingCategory Edit([FromBody] SystemSettingCategory systemSettingCategory)
        {
            return _systemSettingCategoryService.Edit(systemSettingCategory);
        }

        /// <summary>
        /// 删除设置分类
        /// </summary>
        [HttpPost]
        public void Del([FromQuery] int id)
        {
            _systemSettingCategoryService.Del(id);
        }

        /// <summary>
        /// 设置分类详细信息
        /// </summary>
        [HttpGet]
        public SystemSettingCategory Detail(int id)
        {
            return _systemSettingCategoryService.Detail(id);
        }
        #endregion
    }
}