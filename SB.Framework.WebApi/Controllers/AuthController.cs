using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using SB.Framework.Core.Attribute;
using SB.Framework.Core.Expand;
using SB.Framework.WebApi.Extensions;
using SB.Framework.Models;
using SB.Framework.Services;

namespace SB.Framework.WebApi.Controllers;

/// <summary>
/// 认证与账户管理（管理面 <c>/admin/auth/*</c>）。
///
/// 接口形态（docs/API_REDESIGN_PLAN.md §1.3）：<b>业务接口一律 JSON 请求体</b>
/// （<c>[FromBody]</c> + 类型化请求 DTO），只有文件上传走 <c>multipart/form-data</c> 并标 <c>[AllowMultipart]</c>。
/// 成功直接返回数据（无信封），失败由全局中间件映射成 ProblemDetails。
/// </summary>
[ApiController,
    Authorize(Policy = AuthSchemes.JwtAdmin)]
    [Route("admin/auth")]
public class AuthController : Controller
{
    private readonly ILogger<AuthController> _logger;
    public IHttpContextAccessor _httpContextAccessor;
    public AdminService _adminService;
    public FileUploadService _fileUploadService;

    public AuthController(ILogger<AuthController> logger, IHttpContextAccessor httpContextAccessor,
        AdminService adminService, FileUploadService fileUploadService)
    {
        _logger = logger;
        _httpContextAccessor = httpContextAccessor;
        _adminService = adminService;
        _fileUploadService = fileUploadService;
    }

    #region 身份认证

    /// <summary>
    /// 登录管理系统。请求体：<c>{ "username": "...", "password": "...", "totpCode": "..." }</c>
    /// </summary>
    [HttpPost("login"), AllowAnonymous, EnableRateLimiting("login")]
    public async Task<object> Login([FromBody] LoginRequest request)
        => await _adminService.LoginAsync(request.Username, request.Password, request.TotpCode);

    /// <summary>
    /// 获取当前登录的管理员信息
    /// </summary>
    [HttpGet("getinfo")]
    public async Task<object> GetInfo() => await _adminService.GetInfoAsync();

    /// <summary>
    /// 退出管理系统（无响应体：HTTP 204）。
    /// 把当前请求携带的 admin token 加入黑名单，使其彻底失效。
    /// 幂等：无 Authorization header / 非 Bearer / 解析失败都不报错，直接 204。
    /// </summary>
    [HttpPost("logout"), AllowAnonymous]
    public async Task<IActionResult> Logout()
    {
        // 从 Authorization header 提取 Bearer token（保留 [AllowAnonymous]：即使 token 已过期也允许调登出）
        var authHeader = Request.Headers["Authorization"].ToString();
        if (string.IsNullOrWhiteSpace(authHeader) ||
            !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return NoContent(); // 幂等：没带 token 直接成功
        }

        var token = authHeader["Bearer ".Length..].Trim();
        if (string.IsNullOrEmpty(token)) return NoContent();

        // 解析 token 的过期时间：成功则用真实 exp；失败/无 exp 时传 null，由服务兜底
        DateTime? expiresAt = null;
        try
        {
            var jwt = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(token);
            var expClaim = jwt.Claims.FirstOrDefault(c => c.Type == "exp");
            if (expClaim != null && long.TryParse(expClaim.Value, out var exp))
            {
                expiresAt = DateTimeOffset.FromUnixTimeSeconds(exp).UtcDateTime;
            }
        }
        catch
        {
            // 解析失败（非 JWT / 签名异常 / 已过期太严重）→ expiresAt 保持 null，服务兜底
        }

        await _adminService.LogoutAsync(token, expiresAt);
        return NoContent();
    }

    /// <summary>
    /// 修改密码
    /// </summary>
    [HttpPost("changepassword")]
    public IActionResult ChangePassword([FromBody] ChangePasswordRequest request)
    {
        _adminService.ChangePassword(request.OldPassword, request.NewPassword);
        return NoContent();
    }

    /// <summary>
    /// 修改头像
    /// </summary>
    [HttpPost("changeavatar")]
    public async Task<IActionResult> ChangeAvatar([FromBody] ChangeAvatarRequest request)
    {
        await _adminService.ChangeAvatarAsync(request.Avatar);
        return NoContent();
    }

    /// <summary>
    /// 修改个人资料
    /// </summary>
    [HttpPost("updateprofile")]
    public async Task<IActionResult> UpdateProfile([FromBody] UpdateProfileRequest request)
    {
        await _adminService.UpdateProfileAsync(request.Name, request.Nickname, request.TimeZone, request.Locale);
        return NoContent();
    }

    #endregion

    #region 文件上传

    /// <summary>
    /// 上传文件（multipart/form-data，字段名固定 <c>file</c>）。
    /// </summary>
    [HttpPost]
    [AllowAnonymous]
    [AllowMultipart("头像/图片类上传，唯一允许的 multipart 入口")]
    public object Upload([FromForm] IFormFile file) => _fileUploadService.Upload(file);

    #endregion

    #region 谷歌验证器

    /// <summary>
    /// 获取绑定谷歌验证器信息
    /// </summary>
    [HttpGet("getgooglecodeinfo")]
    public object GetGoogleCodeInfo() => _adminService.GetGoogleCodeInfo();

    /// <summary>
    /// 获取验证器二维码
    /// </summary>
    [HttpGet("getgooglecodeqr")]
    public object GetGoogleCodeQR() => _adminService.GetGoogleCodeQR();

    /// <summary>
    /// 绑定验证器
    /// </summary>
    [HttpPost("postbindgooglecode")]
    public IActionResult PostBindGoogleCode([FromBody] BindGoogleCodeRequest request)
    {
        _adminService.BindGoogleCode(request.Code, request.Password);
        return NoContent();
    }

    /// <summary>
    /// 解绑谷歌验证器
    /// </summary>
    [HttpPost("unbindgooglecode")]
    public IActionResult UnbindGoogleCode([FromBody] UnbindGoogleCodeRequest request)
    {
        _adminService.UnbindGoogleCode(request.TotpCode, request.Password);
        return NoContent();
    }

    #endregion

    #region 请求 DTO

    /// <summary>登录请求体</summary>
    public sealed record LoginRequest
    {
        /// <summary>用户名</summary>
        public string Username { get; set; } = "";
        /// <summary>密码</summary>
        public string Password { get; set; } = "";
        /// <summary>谷歌验证码（未绑定验证器时传空串）</summary>
        public string TotpCode { get; set; } = "";
    }

    /// <summary>修改密码请求体</summary>
    public sealed record ChangePasswordRequest
    {
        public string OldPassword { get; set; } = "";
        public string NewPassword { get; set; } = "";
    }

    /// <summary>修改头像请求体</summary>
    public sealed record ChangeAvatarRequest
    {
        /// <summary>新头像 URL</summary>
        public string Avatar { get; set; } = "";
    }

    /// <summary>修改个人资料请求体</summary>
    public sealed record UpdateProfileRequest
    {
        public string Name { get; set; } = "";
        public string Nickname { get; set; } = "";

        /// <summary>
        /// IANA 时区 ID（如 Asia/Shanghai、Asia/Phnom_Penh）。
        /// null = 不修改该字段；空串 = 清空（前端回退到浏览器时区）。
        /// </summary>
        public string? TimeZone { get; set; }

        /// <summary>
        /// 语言标识（如 zh-CN、en-US）。
        /// null = 不修改该字段；空串 = 清空（前端回退到浏览器语言）。
        /// </summary>
        public string? Locale { get; set; }
    }

    /// <summary>绑定验证器请求体</summary>
    public sealed record BindGoogleCodeRequest
    {
        public string Code { get; set; } = "";
        public string Password { get; set; } = "";
    }

    /// <summary>解绑验证器请求体</summary>
    public sealed record UnbindGoogleCodeRequest
    {
        public string TotpCode { get; set; } = "";
        public string Password { get; set; } = "";
    }

    #endregion
}
