using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using SB.Framework.Core.Util;
using SB.Framework.Models;
using SB.Framework.Services;

namespace SB.Framework.WebApi.Controllers
{
    [ApiController, Authorize(Policy = "JwtAdmin"), Route("admin/emailconfig")]
    public class EmailConfigController : Controller
    {
        private readonly IFreeSql _fsql;
        private readonly ILogger<EmailConfigController> _logger;

        public EmailConfigController(IFreeSql fsql, ILogger<EmailConfigController> logger)
        {
            _fsql = fsql;
            _logger = logger;
        }

        #region SMTP 配置管理

        [HttpGet("getconfig")]
        public async Task<object> GetConfig()
        {
            var config = await _fsql.Select<EmailConfig>().OrderBy(c => c.Id).FirstAsync();
            if (config == null)
                return new { };

            return new
            {
                config.Id, config.SmtpServer, config.SmtpPort, config.Username,
                Password = string.IsNullOrEmpty(config.Password) ? "" : "******",
                config.FromEmail, config.FromName, config.EnableSsl, config.IsActive,
                config.CreatedAt, config.UpdatedAt
            };
        }

        [HttpPost("saveconfig")]
        public async Task SaveConfig([FromBody] EmailConfigSaveDto dto)
        {
            var config = await _fsql.Select<EmailConfig>().OrderBy(c => c.Id).FirstAsync();

            if (config == null)
            {
                config = new EmailConfig
                {
                    SmtpServer = dto.SmtpServer, SmtpPort = dto.SmtpPort,
                    Username = dto.Username, Password = dto.Password,
                    FromEmail = dto.FromEmail, FromName = dto.FromName,
                    EnableSsl = dto.EnableSsl, IsActive = dto.IsActive,
                    CreatedAt = AppTime.UtcNow, UpdatedAt = AppTime.UtcNow
                };
                await _fsql.Insert(config).ExecuteAffrowsAsync();
            }
            else
            {
                config.SmtpServer = dto.SmtpServer;
                config.SmtpPort = dto.SmtpPort;
                config.Username = dto.Username;
                if (!string.IsNullOrEmpty(dto.Password) && dto.Password != "******")
                    config.Password = dto.Password;
                config.FromEmail = dto.FromEmail;
                config.FromName = dto.FromName;
                config.EnableSsl = dto.EnableSsl;
                config.IsActive = dto.IsActive;
                config.UpdatedAt = AppTime.UtcNow;

                await _fsql.Update<EmailConfig>().SetSource(config).ExecuteAffrowsAsync();
            }
        }

        #endregion

        #region 邮件模板管理

        [HttpGet("gettemplates")]
        public async Task<PagedResult<EmailTemplate>> GetTemplates(int page = 1, int pageSize = 20)
        {
            var list = await _fsql.Select<EmailTemplate>().OrderBy(t => t.Id).Page(page, pageSize).ToListAsync();
            var total = await _fsql.Select<EmailTemplate>().CountAsync();
            return PagedResult<EmailTemplate>.From(list, total, page, pageSize);
        }

        [HttpGet("gettemplate")]
        public async Task<EmailTemplate> GetTemplate(int id)
        {
            var template = await _fsql.Select<EmailTemplate>().Where(t => t.Id == id).FirstAsync();
            if (template == null) throw ApiException.NotFound("模板不存在");
            return template;
        }

        [HttpPost("savetemplate")]
        public async Task SaveTemplate([FromBody] EmailTemplateSaveDto dto)
        {
            if (dto.Id == 0)
            {
                var exists = await _fsql.Select<EmailTemplate>().Where(t => t.Code == dto.Code).AnyAsync();
                if (exists) throw ApiException.BusinessRule("模板代码已存在");

                var template = new EmailTemplate
                {
                    Code = dto.Code, Name = dto.Name, Subject = dto.Subject,
                    Body = dto.Body, IsActive = dto.IsActive,
                    CreatedAt = AppTime.UtcNow, UpdatedAt = AppTime.UtcNow
                };
                await _fsql.Insert(template).ExecuteAffrowsAsync();
                return;
            }
            else
            {
                var template = await _fsql.Select<EmailTemplate>().Where(t => t.Id == dto.Id).FirstAsync();
                if (template == null) throw ApiException.NotFound("模板不存在");

                var codeExists = await _fsql.Select<EmailTemplate>().Where(t => t.Code == dto.Code && t.Id != dto.Id).AnyAsync();
                if (codeExists) throw ApiException.BusinessRule("模板代码已被其他模板使用");

                template.Code = dto.Code;
                template.Name = dto.Name;
                template.Subject = dto.Subject;
                template.Body = dto.Body;
                template.IsActive = dto.IsActive;
                template.UpdatedAt = AppTime.UtcNow;

                await _fsql.Update<EmailTemplate>().SetSource(template).ExecuteAffrowsAsync();
                return;
            }
        }

        #endregion

        #region 邮件日志管理

        [HttpGet("getlogs")]
        public async Task<PagedResult<EmailLog>> GetLogs(int page = 1, int pageSize = 20, EmailStatus? status = null)
        {
            var query = _fsql.Select<EmailLog>();
            if (status.HasValue)
                query = query.Where(l => l.Status == status.Value);

            var list = await query.OrderByDescending(l => l.Id).Page(page, pageSize).ToListAsync();
            var total = await query.CountAsync();
            return PagedResult<EmailLog>.From(list, total, page, pageSize);
        }

        [HttpGet("getlog")]
        public async Task<EmailLog> GetLog(int id)
        {
            var log = await _fsql.Select<EmailLog>().Where(l => l.Id == id).FirstAsync();
            if (log == null) throw ApiException.NotFound("日志不存在");
            return log;
        }

        #endregion

        #region Resend 配置管理

        [HttpGet("getresendconfig")]
        public async Task<object> GetResendConfig()
        {
            var apiKey = (await _fsql.Select<SystemSetting>().Where(s => s.Key == "Email_ResendApiKey").FirstAsync())?.DataContent;
            var fromEmail = (await _fsql.Select<SystemSetting>().Where(s => s.Key == "Email_ResendFromEmail").FirstAsync())?.DataContent;
            var fromName = (await _fsql.Select<SystemSetting>().Where(s => s.Key == "Email_ResendFromName").FirstAsync())?.DataContent;

            return new
            {
                ApiKey = string.IsNullOrEmpty(apiKey) ? "" : "******",
                FromEmail = fromEmail ?? "",
                FromName = fromName ?? ""
            };
        }

        [HttpPost("saveresendconfig")]
        public async Task SaveResendConfig([FromBody] ResendConfigSaveDto dto)
        {
            if (!string.IsNullOrEmpty(dto.ApiKey) && dto.ApiKey != "******")
                await SaveSystemSettingAsync("Email_ResendApiKey", dto.ApiKey);
            await SaveSystemSettingAsync("Email_ResendFromEmail", dto.FromEmail);
            await SaveSystemSettingAsync("Email_ResendFromName", dto.FromName);
        }

        [HttpGet("getprovider")]
        public async Task<object> GetProvider()
        {
            var setting = await _fsql.Select<SystemSetting>().Where(s => s.Key == "Email_Provider").FirstAsync();
            return new { Provider = setting?.DataContent ?? "GoogleSmtp" };
        }

        [HttpPost("setprovider")]
        public async Task SetProvider([FromBody] SetProviderRequest request)
        {
            await SaveSystemSettingAsync("Email_Provider", request.Provider);
        }

        private async Task SaveSystemSettingAsync(string key, string value)
        {
            var setting = await _fsql.Select<SystemSetting>().Where(s => s.Key == key).FirstAsync();
            if (setting == null)
            {
                setting = new SystemSetting
                {
                    Key = key, Name = key, DataContent = value,
                    DisplayType = SystemSettingDisplayType.Input, CantDelete = true
                };
                await _fsql.Insert(setting).ExecuteAffrowsAsync();
            }
            else
            {
                setting.DataContent = value;
                await _fsql.Update<SystemSetting>().SetSource(setting).ExecuteAffrowsAsync();
            }
        }

        #endregion
    }

    /// <summary>切换邮件服务商请求体</summary>
    public sealed record SetProviderRequest
    {
        public string Provider { get; set; } = "";
    }

    public class ResendConfigSaveDto
    {
        public string ApiKey { get; set; } = null!;
        public string FromEmail { get; set; } = null!;
        public string FromName { get; set; } = null!;
    }

    public class EmailConfigSaveDto
    {
        public string SmtpServer { get; set; } = null!;
        public int SmtpPort { get; set; }
        public string Username { get; set; } = null!;
        public string Password { get; set; } = null!;
        public string FromEmail { get; set; } = null!;
        public string FromName { get; set; } = null!;
        public bool EnableSsl { get; set; }
        public bool IsActive { get; set; }
    }

    public class EmailTemplateSaveDto
    {
        public int Id { get; set; }
        public string Code { get; set; } = null!;
        public string Name { get; set; } = null!;
        public string Subject { get; set; } = null!;
        public string Body { get; set; } = null!;
        public bool IsActive { get; set; }
    }
}

