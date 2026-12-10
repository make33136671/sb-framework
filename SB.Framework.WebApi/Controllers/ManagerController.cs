using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using SB.Framework.Models;
using SB.Framework.Services;
using System.Collections.Generic;

namespace SB.Framework.WebApi.Controllers
{
    /// <summary>
    /// 管理员 / 角色 / 角色菜单权限管理。
    ///
    /// 接口形态（docs/API_REDESIGN_PLAN.md §1.3）：业务接口一律 JSON 请求体
    /// （<c>[FromBody]</c> + 类型化请求 DTO），本控制器无文件上传，因此不出现 <c>[FromForm]</c>。
    /// 成功直接返回数据（无信封），失败由全局中间件映射成 ProblemDetails；
    /// 纯命令接口返回 <c>void</c>（HTTP 204），删除类用 <c>[HttpDelete]</c> + <c>[FromQuery]</c> id。
    /// </summary>
    [ApiController, Authorize(Policy = "JwtAdmin"), Route("admin/manager")]
    public class ManagerController : Controller
    {
        private readonly ILogger<ManagerController> _logger;
        private readonly AdminService _adminService;
        private readonly AdminRoleService _adminRoleService;
        private readonly AdminRoleMenuService _roleMenuService;

        public ManagerController(ILogger<ManagerController> logger,
            AdminService adminService,
            AdminRoleService adminRoleService,
            AdminRoleMenuService roleMenuService)
        {
            _logger = logger;
            _adminService = adminService;
            _adminRoleService = adminRoleService;
            _roleMenuService = roleMenuService;
        }

        #region 管理员

        /// <summary>
        /// 获取管理员列表
        /// </summary>
        [HttpGet("list")]
        public PagedResult<object> List(string username = "", string name = "", int? roleId = null, string field = "", string order = "", int page = 1, int pageSize = 10)
        {
            return _adminService.GetList(username, name, roleId, field, order, page, pageSize);
        }

        /// <summary>
        /// 添加管理员。请求体：<c>{ "username", "password", "name", "avatar", "roleId", "status", "nickname" }</c>
        /// </summary>
        [HttpPost("add")]
        public object Add([FromBody] AdminSaveRequest request)
        {
            var admin = new Admin
            {
                Username = request.Username,
                Password = request.Password,
                Name = request.Name,
                Avatar = request.Avatar,
                RoleId = request.RoleId,
                Nickname = request.Nickname,
            };
            return _adminService.Create(admin);
        }

        /// <summary>
        /// 编辑管理员。请求体同 <see cref="Add"/>，额外需要 <c>id</c>
        /// </summary>
        [HttpPost("edit")]
        public object Edit([FromBody] AdminSaveRequest request)
        {
            var admin = new Admin
            {
                Id = request.Id,
                Username = request.Username,
                Password = request.Password,
                Name = request.Name,
                Avatar = request.Avatar,
                RoleId = request.RoleId,
                Nickname = request.Nickname,
            };
            return _adminService.Edit(admin);
        }

        /// <summary>
        /// 删除管理员（HTTP 204）
        /// </summary>
        [HttpDelete("del")]
        public void Del([FromQuery] int id)
        {
            _adminService.Del(id);
        }

        /// <summary>
        /// 获取管理员详情
        /// </summary>
        [HttpGet("detail")]
        public object Detail(int id)
        {
            return _adminService.Detail(id);
        }

        /// <summary>
        /// 超级管理员重置他人谷歌验证器（HTTP 204）
        /// </summary>
        [HttpPost("resetgooglecode")]
        public void ResetGoogleCode([FromBody] ResetGoogleCodeRequest request)
        {
            _adminService.ResetGoogleCode(request.AdminId);
        }

        #endregion

        #region 角色

        /// <summary>
        /// 获取角色列表
        /// </summary>
        [HttpGet("rolelist")]
        public PagedResult<object> RoleList(string name = "", string roleKey = "", string field = "", string order = "", int page = 1, int pageSize = 10)
        {
            return _adminRoleService.GetList(name, roleKey, field, order, page, pageSize);
        }

        /// <summary>
        /// 查询角色
        /// </summary>
        [HttpGet("queryadminrole")]
        public PagedResult<object> QueryAdminRole(string key) => _adminRoleService.QueryAdminRole(key);

        /// <summary>
        /// 添加角色。请求体：<c>{ "name", "roleKey" }</c>
        /// </summary>
        [HttpPost("roleadd")]
        public AdminRole RoleAdd([FromBody] RoleSaveRequest request)
        {
            var role = new AdminRole
            {
                Name = request.Name,
                RoleKey = request.RoleKey,
            };
            return _adminRoleService.Create(role);
        }

        /// <summary>
        /// 编辑角色。请求体同 <see cref="RoleAdd"/>，额外需要 <c>id</c>
        /// </summary>
        [HttpPost("roleedit")]
        public AdminRole RoleEdit([FromBody] RoleSaveRequest request)
        {
            var role = new AdminRole
            {
                Id = request.Id,
                Name = request.Name,
                RoleKey = request.RoleKey,
            };
            return _adminRoleService.Edit(role);
        }

        /// <summary>
        /// 删除角色（HTTP 204）
        /// </summary>
        [HttpDelete("roledel")]
        public void RoleDel([FromQuery] int id)
        {
            _adminRoleService.Del(id);
        }

        /// <summary>
        /// 获取角色详情
        /// </summary>
        [HttpGet("roledetail")]
        public AdminRole RoleDetail(int id)
        {
            return _adminRoleService.Detail(id);
        }

        #endregion

        #region 角色菜单权限

        /// <summary>
        /// 获取角色的菜单ID列表
        /// </summary>
        [HttpGet("getmenuids")]
        public List<int> GetMenuIds(int roleId)
        {
            return _roleMenuService.GetMenuIdsByRoleId(roleId);
        }

        /// <summary>
        /// 获取角色的菜单详情
        /// </summary>
        [HttpGet("getmenusdetail")]
        public List<Menu> GetMenusDetail(int roleId)
        {
            return _roleMenuService.GetRoleMenusWithDetail(roleId);
        }

        /// <summary>
        /// 批量设置角色的菜单权限（HTTP 204）。
        /// 请求体：<c>{ "roleId": 1, "menuIds": "1,2,3" }</c>
        /// </summary>
        [HttpPost("setmenus")]
        public void SetMenus([FromBody] SetMenusRequest request)
        {
            var menuIdList = new List<int>();
            if (!string.IsNullOrEmpty(request.MenuIds))
            {
                menuIdList = request.MenuIds.Split(',')
                    .Select(id => int.TryParse(id.Trim(), out int menuId) ? menuId : 0)
                    .Where(id => id > 0)
                    .ToList();
            }

            _roleMenuService.SetMenusForRole(request.RoleId, menuIdList);
        }

        /// <summary>
        /// 为角色添加菜单权限
        /// </summary>
        [HttpPost("addmenu")]
        public AdminRoleMenu AddMenu([FromBody] RoleMenuRequest request)
        {
            return _roleMenuService.AddMenuToRole(request.RoleId, request.MenuId);
        }

        /// <summary>
        /// 移除角色的菜单权限（HTTP 204）
        /// </summary>
        [HttpPost("removemenu")]
        public void RemoveMenu([FromBody] RoleMenuRequest request)
        {
            _roleMenuService.RemoveMenuFromRole(request.RoleId, request.MenuId);
        }

        /// <summary>
        /// 复制角色菜单权限（HTTP 204）
        /// </summary>
        [HttpPost("copymenus")]
        public void CopyMenus([FromBody] CopyMenusRequest request)
        {
            _roleMenuService.CopyMenuPermissions(request.FromRoleId, request.ToRoleId);
        }

        /// <summary>
        /// 获取拥有指定菜单的角色列表
        /// </summary>
        [HttpGet("getrolesbymenu")]
        public List<AdminRole> GetRolesByMenu(int menuId)
        {
            return _roleMenuService.GetRolesByMenuId(menuId);
        }

        #endregion

        #region 请求 DTO

        /// <summary>新增 / 编辑管理员请求体（编辑时需带 <see cref="Id"/>）</summary>
        public sealed record AdminSaveRequest
        {
            public int Id { get; set; } = default;
            public string Username { get; set; } = "";
            public string Password { get; set; } = "";
            public string Name { get; set; } = "";
            public string? Nickname { get; set; } = null;
            public string? Avatar { get; set; } = null;
            public int RoleId { get; set; } = default;
        }

        /// <summary>重置他人谷歌验证器请求体</summary>
        public sealed record ResetGoogleCodeRequest
        {
            public int AdminId { get; set; } = default;
        }

        /// <summary>新增 / 编辑角色请求体（编辑时需带 <see cref="Id"/>）</summary>
        public sealed record RoleSaveRequest
        {
            public int Id { get; set; } = default;
            public string Name { get; set; } = "";
            public string RoleKey { get; set; } = "";
        }

        /// <summary>批量设置角色菜单权限请求体（menuIds 为逗号分隔的菜单 ID）</summary>
        public sealed record SetMenusRequest
        {
            public int RoleId { get; set; } = default;
            public string MenuIds { get; set; } = "";
        }

        /// <summary>角色 + 菜单标识请求体</summary>
        public sealed record RoleMenuRequest
        {
            public int RoleId { get; set; } = default;
            public int MenuId { get; set; } = default;
        }

        /// <summary>复制角色菜单权限请求体</summary>
        public sealed record CopyMenusRequest
        {
            public int FromRoleId { get; set; } = default;
            public int ToRoleId { get; set; } = default;
        }

        #endregion
    }
}
