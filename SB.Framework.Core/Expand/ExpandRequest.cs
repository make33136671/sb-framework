using Microsoft.AspNetCore.Http;
using SB.Framework.Core;

namespace SB.Framework.Core.Expand
{
    public static class ExpandHttpContext
    {
        /// <summary>
        /// 当前请求的Host域名
        /// </summary>
        public static string RequestHost(this HttpContext context)
        {
            string host = $"{context.Request.Host}";
            return host;
        }

        /// <summary>
        /// 对外访问根地址（含 scheme + 端口），用于拼静态资源 / 上传文件等绝对 URL。
        ///
        /// 解析优先级（docs/API_REDESIGN_PLAN.md §4.2「声明式优先，header 兜底」）：
        /// 1. <see cref="AppGlobal.AppSettings"/>.ServerUrl —— 配了就直接用，不做任何 header 解析；
        /// 2. X-Forwarded-Host / X-Forwarded-Port（由 ForwardedHeaders 中间件按信任策略还原）；
        /// 3. Request.Host（直连、无反代时）。
        /// 端口是这里的历史痛点：nginx 的 <c>$host</c> 不含端口，必须靠 <c>$http_host</c>
        /// 或 X-Forwarded-Port 才能保住，否则 <c>:9200</c> 一丢就撞到别的站点。
        /// </summary>
        public static string RequestHostWithScheme(this HttpContext context)
        {
            // ① 声明式配置优先：权威地址，不做任何 header 解析
            var declared = AppGlobal.AppSettings?.ServerUrl?.Trim();
            if (!string.IsNullOrEmpty(declared))
                return declared.TrimEnd('/');

            // ② header 兜底。ForwardedHeaders 中间件正常情况下已把 X-Forwarded-* 应用回
            //    Request.Scheme / Request.Host；这里再兜一层，兼容中间件未挂载的老部署。
            var scheme = context.Request.Scheme;
            if (string.IsNullOrEmpty(scheme))
                scheme = "http";

            var forwardedHost = context.Request.Headers["X-Forwarded-Host"].FirstOrDefault();
            var forwardedPort = context.Request.Headers["X-Forwarded-Port"].FirstOrDefault();

            string hostname;
            int? port;

            if (!string.IsNullOrEmpty(forwardedHost))
            {
                // X-Forwarded-Host 可能是逗号分隔的链（client, proxy1, proxy2），取第一个
                var first = forwardedHost.Split(',')[0].Trim();
                var parts = first.Split(':');
                hostname = parts[0];
                port = parts.Length == 2 && int.TryParse(parts[1], out var p) ? p : (int?)null;
            }
            else
            {
                hostname = context.Request.Host.Host;
                port = context.Request.Host.Port;
            }

            // X-Forwarded-Port 优先于 Host 里解析出的端口（nginx 显式声明的是外部端口）
            if (port is null && int.TryParse(forwardedPort, out var fp))
                port = fp;

            // 80/443 默认端口不拼（保持 URL 干净；非默认端口一律保留，这正是丢端口的根因）
            if (port.HasValue && port.Value != 80 && port.Value != 443)
                return $"{scheme}://{hostname}:{port.Value}";

            return $"{scheme}://{hostname}";
        }

        /// <summary>
        /// 当前请求的Origin
        /// </summary>
        public static string RequestOrigin(this HttpContext context)
        {
            context.Request.Headers.TryGetValue("origin", out Microsoft.Extensions.Primitives.StringValues origin);

            if (origin.Count<=0) {
                context.Request.Headers.TryGetValue("referer", out origin);
            }

            if (origin.Count <= 0)
            {
                return "";
            }

            string host = origin.ToString();

            host = host.Replace("https://", "").Replace("http://", "").Replace("/","");

            return host;
        }

      
    }
}