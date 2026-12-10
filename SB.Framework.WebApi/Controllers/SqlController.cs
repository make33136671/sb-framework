using Microsoft.AspNetCore.Authorization;
using SB.Framework.WebApi.Extensions;
using Microsoft.AspNetCore.Mvc;
using SB.Framework.Models;
using SB.Framework.Services;

namespace SB.Framework.WebApi.Controllers
{
    [ApiController, Authorize(AuthenticationSchemes = AuthSchemes.JwtAdmin), Route("[controller]/[action]")]
    public class SqlController : Controller
    {
        private readonly SqlService _service;

        public SqlController(SqlService service)
        {
            _service = service;
        }

        /// <summary>
        /// 执行 SQL
        /// </summary>
        [HttpPost]
        public object Execute([FromBody] ExecuteSqlRequest request)
        {
            return _service.Execute(request.Sql);
        }

        /// <summary>
        /// 导出查询结果为 CSV
        /// </summary>
        /// <exception cref="ApiException">导出失败（400，由全局中间件映射为 ProblemDetails）</exception>
        [HttpPost]
        public IActionResult ExportCsv([FromBody] ExecuteSqlRequest request)
        {
            try
            {
                var (data, fileName) = _service.ExportCsv(request.Sql);
                return File(data, "text/csv; charset=utf-8", fileName);
            }
            catch (ApiException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw ApiException.BadRequest($"导出失败: {ex.Message}");
            }
        }

        /// <summary>执行 / 导出 SQL 的请求体</summary>
        public sealed record ExecuteSqlRequest
        {
            /// <summary>要执行的 SQL 语句</summary>
            public string Sql { get; set; } = "";
        }
    }
}
