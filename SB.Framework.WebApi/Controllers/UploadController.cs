using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SB.Framework.Core;
using SB.Framework.Core.Attribute;
using SB.Framework.Core.Expand;
using SB.Framework.Models;
using SB.Framework.Models.Dto;
using SB.Framework.Services;

namespace SB.Framework.WebApi.Controllers
{
    /// <summary>
    /// 上传相关接口（直传 + 切片 + 配置）。
    ///
    /// 接口形态（docs/API_REDESIGN_PLAN.md §1.3）：真正带 <see cref="IFormFile"/> 的接口才走
    /// <c>multipart/form-data</c> 并标 <c>[AllowMultipart]</c>；其余（初始化 / 合并等只有标量参数的）
    /// 一律 JSON 请求体（<c>[FromBody]</c> + 类型化请求 DTO）。
    /// 成功直接返回数据（无信封），失败由全局中间件映射成 ProblemDetails。
    /// </summary>
    [ApiController, Authorize(Policy = "JwtAdmin"), Route("admin/upload")]
    public class UploadController : Controller
    {
        private readonly FileUploadService _fileUploadService;
        private readonly ChunkUploadService _chunkUploadService;
        private readonly IHttpContextAccessor _httpContextAccessor;

        /// <summary>
        /// 注入直传 + 切片两个 Service 与 HttpContext 访问器
        /// </summary>
        public UploadController(
            FileUploadService fileUploadService,
            ChunkUploadService chunkUploadService,
            IHttpContextAccessor httpContextAccessor)
        {
            _fileUploadService = fileUploadService;
            _chunkUploadService = chunkUploadService;
            _httpContextAccessor = httpContextAccessor;
        }

        /// <summary>
        /// 获取上传配置（前端启动时拉一次缓存使用）
        /// </summary>
        [HttpGet("config")]
        public UploadConfigDto Config()
        {
            var cfg = AppGlobal.AppSettings.UploadConfig;
            var host = _httpContextAccessor.HttpContext!.RequestHostWithScheme();
            return new UploadConfigDto
            {
                MaxFileSizeMB = cfg.MaxFileSizeMB,
                ChunkThresholdMB = cfg.ChunkThresholdMB,
                MaxConcurrent = cfg.MaxConcurrent,
                AllowedExtensions = cfg.AllowedExtensions,
                UrlPrefix = host
            };
        }

        /// <summary>
        /// 直传单个文件（小文件场景）
        /// 注意：必须显式写 "direct" 子路径 —— 下面的 ChunkUpload 也用无参 [HttpPost]，
        /// 两个都落在 /admin/upload 会导致 "matched multiple endpoints" 500。
        /// 前端 api.upload 调的正是 /admin/upload/direct，与此处保持一致。
        /// </summary>
        [HttpPost("direct")]
        [AllowMultipart("文件直传：唯一的二进制载体，只能 multipart/form-data")]
        [RequestSizeLimit(2L * 1024 * 1024 * 1024)]
        public object Direct(IFormFile file)
        {
            return _fileUploadService.Upload(file);
        }

        /// <summary>
        /// 初始化分片上传：秒传检测 / 断点续传 / 新建会话（JSON 请求体）
        /// </summary>
        [HttpPost("chunkinit")]
        public object ChunkInit([FromBody] ChunkInitRequest request)
        {
            return _chunkUploadService.Init(request.FileName, request.FileSize, request.FileMd5);
        }

        /// <summary>
        /// 上传单个分片
        /// 显式 "chunkupload" 子路径，避开与 Direct 的 /admin/upload 冲突。
        /// </summary>
        [HttpPost("chunkupload")]
        [AllowMultipart("分片上传：分片二进制只能随 multipart/form-data 传输")]
        [RequestSizeLimit(20 * 1024 * 1024)]
        public void ChunkUpload([FromForm] string uploadId, [FromForm] int chunkIndex, IFormFile chunk)
        {
            _chunkUploadService.Upload(uploadId, chunkIndex, chunk);
        }

        /// <summary>
        /// 合并所有分片为最终文件（JSON 请求体）
        /// </summary>
        [HttpPost("chunkmerge")]
        public object ChunkMerge([FromBody] ChunkMergeRequest request)
        {
            return _chunkUploadService.Merge(request.UploadId);
        }

        /// <summary>
        /// 查询上传进度（含已上传分片列表）
        /// </summary>
        [HttpGet("chunkprogress")]
        public object ChunkProgress(string uploadId)
        {
            return _chunkUploadService.Progress(uploadId);
        }

        #region 请求 DTO

        /// <summary>初始化分片上传请求体</summary>
        public sealed record ChunkInitRequest
        {
            /// <summary>原始文件名（含扩展名）</summary>
            public string FileName { get; set; } = "";
            /// <summary>文件总字节数</summary>
            public long FileSize { get; set; } = default;
            /// <summary>整个文件的 MD5（用于秒传命中判断）</summary>
            public string FileMd5 { get; set; } = "";
        }

        /// <summary>合并分片请求体</summary>
        public sealed record ChunkMergeRequest
        {
            /// <summary>分片上传会话 ID</summary>
            public string UploadId { get; set; } = "";
        }

        #endregion
    }
}
