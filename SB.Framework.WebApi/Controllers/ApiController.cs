using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using SB.Framework.Core.Attribute;
using SB.Framework.Services;
using SB.Framework.Models;
using SB.Framework.Core.Expand;
using SB.Framework.WebApi.Extensions;


namespace SB.Framework.WebApi.Controllers;

/// <summary>
/// 用户面公开接口（<c>/api/*</c>，H5 / App / 第三方用户 token）。
///
/// 接口形态（docs/API_REDESIGN_PLAN.md §1.3）：<b>业务接口一律 JSON 请求体</b>
/// （<c>[FromBody]</c> + 类型化请求 DTO），只有文件上传走 <c>multipart/form-data</c> 并标 <c>[AllowMultipart]</c>。
/// 成功直接返回数据（无信封），失败由全局中间件映射成 ProblemDetails。
/// </summary>
[ApiController,
    Authorize(Policy = AuthSchemes.JwtApp),
    Route("api")]
public class ApiController : Controller
{
    private readonly ILogger<ApiController> _logger;
    public IHttpContextAccessor _httpContextAccessor;
    public CommonService _commonService;
    public AppService _appService;
    public FileUploadService _fileUploadService;
    public ApiAuthService _authService;
    public IVerificationCodeService _verificationCodeService;

    public ApiController(ILogger<ApiController> logger,
        IHttpContextAccessor httpContextAccessor,
        AdminService adminService,
        CommonService commonService,
        AppService appService,
        FileUploadService fileUploadService,
        ApiAuthService authService,
        IVerificationCodeService verificationCodeService)
    {
        _logger = logger;
        _httpContextAccessor = httpContextAccessor;
        _commonService = commonService;
        _appService = appService;
        _fileUploadService = fileUploadService;
        _authService = authService;
        _verificationCodeService = verificationCodeService;
    }

    #region 认证

    /// <summary>用户登录。请求体：<c>{ "username": "...", "password": "..." }</c></summary>
    [HttpPost("authlogin"), AllowAnonymous]
    public object AuthLogin([FromBody] AppLoginRequest request)
        => _authService.Login(request.Username, request.Password);

    /// <summary>用户注册。请求体：<c>{ "username", "password", "name", "inviteCode" }</c></summary>
    [HttpPost("authregister"), AllowAnonymous]
    public object AuthRegister([FromBody] AppRegisterRequest request)
        => _authService.Register(request.Username, request.Password, request.Name, request.InviteCode);

    /// <summary>找回密码（纯命令，无响应体）</summary>
    [HttpPost("authforgotpassword"), AllowAnonymous]
    public void AuthForgotPassword([FromBody] AppForgotPasswordRequest request)
        => _authService.ForgotPassword(request.Username);

    /// <summary>当前登录用户的账号信息</summary>
    [HttpGet("authinfo")]
    public object AuthInfo() => _authService.GetInfo();

    /// <summary>修改昵称（纯命令，无响应体）</summary>
    [HttpPost("authupdatenickname")]
    public void AuthUpdateNickname([FromBody] AppUpdateNicknameRequest request)
        => _authService.UpdateNickname(request.Name);

    /// <summary>修改头像（纯命令，无响应体）</summary>
    [HttpPost("authupdateavatar")]
    public void AuthUpdateAvatar([FromBody] AppUpdateAvatarRequest request)
        => _authService.UpdateAvatar(request.Avatar);

    /// <summary>退出登录（纯命令，无响应体，200 即成功）</summary>
    [HttpPost("authlogout")]
    public void AuthLogout()
    {
        // 原 Result.Success("退出成功")：只有提示文案、没有数据，收敛为无响应体命令端点
    }

    /// <summary>提交实名认证（纯命令，无响应体）</summary>
    [HttpPost("authsubmitrealname")]
    public void AuthSubmitRealName([FromBody] AppSubmitRealNameRequest request)
        => _authService.SubmitRealName(request.RealName, request.IdNumber, request.IdFrontImage, request.IdBackImage);

    /// <summary>当前用户的实名认证信息</summary>
    [HttpGet("authrealnameinfo")]
    public object AuthRealNameInfo() => _authService.GetRealNameInfo();

    #endregion

    #region 安全

    /// <summary>修改登录密码（纯命令，无响应体）</summary>
    [HttpPost("securitychangeloginpassword")]
    public void SecurityChangeLoginPassword([FromBody] AppChangePasswordRequest request)
        => _authService.ChangeLoginPassword(request.OldPassword, request.NewPassword);

    /// <summary>修改支付密码（纯命令，无响应体）</summary>
    [HttpPost("securitychangepaymentpassword")]
    public void SecurityChangePaymentPassword([FromBody] AppChangePasswordRequest request)
        => _authService.ChangePaymentPassword(request.OldPassword, request.NewPassword);

    #endregion

    #region 验证码

    /// <summary>发送邮箱验证码（纯命令，无响应体）</summary>
    [HttpPost("sendverificationcode"), AllowAnonymous]
    public async Task SendVerificationCode([FromBody] SendVerificationCodeRequest request)
        => await _verificationCodeService.SendVerificationCodeAsync(request.Email, request.Type);

    /// <summary>校验邮箱验证码（纯命令，无响应体）</summary>
    [HttpPost("verifycode"), AllowAnonymous]
    public async Task VerifyCode([FromBody] VerifyCodeRequest request)
        => await _verificationCodeService.VerifyCodeAsync(request.Email, request.Code, request.Type);

    #endregion

    #region 文件上传

    /// <summary>
    /// 上传文件（multipart/form-data，字段名固定 <c>file</c>）。
    /// </summary>
    [HttpPost]
    [AllowAnonymous]
    [AllowMultipart("用户头像/凭证图片上传，唯一允许的 multipart 入口")]
    public object Upload([FromForm] IFormFile file) => _fileUploadService.Upload(file);

    #endregion

    #region 请求 DTO

    /// <summary>用户登录请求体</summary>
    public sealed record AppLoginRequest
    {
        /// <summary>用户名</summary>
        public string Username { get; set; } = "";
        /// <summary>密码</summary>
        public string Password { get; set; } = "";
    }

    /// <summary>用户注册请求体</summary>
    public sealed record AppRegisterRequest
    {
        public string Username { get; set; } = "";
        public string Password { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary>邀请码（可选）</summary>
        public string? InviteCode { get; set; } = null;
    }

    /// <summary>找回密码请求体</summary>
    public sealed record AppForgotPasswordRequest
    {
        /// <summary>用户名或邮箱</summary>
        public string Username { get; set; } = "";
    }

    /// <summary>修改昵称请求体</summary>
    public sealed record AppUpdateNicknameRequest
    {
        public string Name { get; set; } = "";
    }

    /// <summary>修改头像请求体</summary>
    public sealed record AppUpdateAvatarRequest
    {
        /// <summary>新头像 URL</summary>
        public string Avatar { get; set; } = "";
    }

    /// <summary>提交实名认证请求体</summary>
    public sealed record AppSubmitRealNameRequest
    {
        public string RealName { get; set; } = "";
        public string IdNumber { get; set; } = "";
        public string IdFrontImage { get; set; } = "";
        public string IdBackImage { get; set; } = "";
    }

    /// <summary>修改登录/支付密码请求体</summary>
    public sealed record AppChangePasswordRequest
    {
        public string OldPassword { get; set; } = "";
        public string NewPassword { get; set; } = "";
    }

    /// <summary>发送验证码请求体</summary>
    public sealed record SendVerificationCodeRequest
    {
        public string Email { get; set; } = "";
        public VerificationCodeType Type { get; set; } = default;
    }

    /// <summary>校验验证码请求体</summary>
    public sealed record VerifyCodeRequest
    {
        public string Email { get; set; } = "";
        public string Code { get; set; } = "";
        public VerificationCodeType Type { get; set; } = default;
    }

    #endregion
}
