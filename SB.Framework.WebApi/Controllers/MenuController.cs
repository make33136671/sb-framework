using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using SB.Framework.WebApi.Extensions;
using SB.Framework.Services;
using SB.Framework.Models;
using Microsoft.AspNetCore.Http;


namespace SB.Framework.WebApi.Controllers;

/// <summary>
/// 菜单管理
/// </summary>
[ApiController,
    Authorize(Policy = AuthSchemes.JwtAdmin),
    Route("admin/menu")]
public class MenuController : Controller
{
    private readonly ILogger<MenuController> _logger;
    public IHttpContextAccessor _httpContextAccessor;
    public AdminService _adminService;
    private readonly MenuService _menuService;
    public MenuController(ILogger<MenuController> logger, IHttpContextAccessor httpContextAccessor, AdminService adminService, MenuService menuService)
    {
        _logger = logger;
        _httpContextAccessor = httpContextAccessor;
        _adminService = adminService;
        _menuService = menuService;
    }


    #region 身份认证
    /// <summary>
    /// 获取当前登录的管理员的权限菜单
    /// </summary>
    [HttpGet(Name = "All")]
    public object All() => _adminService.MenuAll();


    #endregion


    #region CURD
    /// <summary>
    /// 更新菜单属性
    /// </summary>
    [HttpPost("updatemenu")]
    public Menu UpdateMenu([FromBody] UpdateMenuRequest request) => _menuService.UpdateMenu(request.Id, request.Field, request.Value);

    /// <summary>
    /// 权限菜单列表
    /// </summary>
    [HttpGet("treelist")]
    public PagedResult<object> TreeList(string name = "", string title = "", string field = "", string order = "", int page = 1, int pageSize = 10)
    {
        return _menuService.GetTreeList(name, title, field, order, page, pageSize);
    }

    /// <summary>
    /// 权限菜单列表
    /// </summary>
    [HttpGet("list")]
    public PagedResult<object> List(string name = "", string title = "", string field = "", string order = "", int page = 1, int pageSize = 10)
    {
        return _menuService.GetList(name, title, field, order, page, pageSize);
    }

    /// <summary>
    /// 查询权限菜单
    /// </summary>
    [HttpGet("querymenu")]
    public PagedResult<object> QueryMenu(string key) => _menuService.QueryMenu(key);

    /// <summary>
    /// 添加权限菜单
    /// </summary>
    [HttpPost("add")]
    public Menu Add([FromBody] Menu menu)
    {
        return _menuService.Create(menu);
    }

    /// <summary>
    /// 更新权限菜单，返回更新后的菜单
    /// </summary>
    [HttpPost("edit")]
    public Menu Edit([FromBody] Menu menu)
    {
        return _menuService.Edit(menu);
    }

    /// <summary>
    /// 删除权限菜单（纯命令，无响应体）
    /// </summary>
    [HttpPost("del")]
    public void Del([FromQuery] int id)
    {
        _menuService.Del(id);
    }

    /// <summary>
    /// 权限菜单详细信息
    /// </summary>
    [HttpGet("detail")]
    public Menu Detail(int id)
    {
        return _menuService.Detail(id);
    }
    #endregion


    #region 请求 DTO

    /// <summary>更新菜单属性请求体</summary>
    public sealed record UpdateMenuRequest
    {
        /// <summary>菜单 Id</summary>
        public int Id { get; set; } = default;
        /// <summary>要更新的字段名</summary>
        public string Field { get; set; } = "";
        /// <summary>字段新值</summary>
        public string Value { get; set; } = "";
    }

    #endregion

}

