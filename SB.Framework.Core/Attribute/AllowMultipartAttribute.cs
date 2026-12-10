using System;

namespace SB.Framework.Core.Attribute
{
    /// <summary>
    /// 白名单标记：允许该 action / controller 使用 <c>multipart/form-data</c> 接收文件。
    ///
    /// 这是 **SB0003（禁止 [FromForm]）** 的唯一豁免通道：
    /// <list type="number">
    ///   <item>action（或 controller）标 <c>[AllowMultipart]</c>；</item>
    ///   <item>参数里确实是 <c>IFormFile / IFormFileCollection / IFormCollection</c>。</item>
    /// </list>
    /// 其他任何表单绑定都会被编译期报错 —— 业务接口的唯一载体是 JSON（<c>[FromBody]</c> + 类型化 DTO），
    /// 详见 docs/API_REDESIGN_PLAN.md §1.3。
    ///
    /// 前端对应写法（唯一入口，见 apps/web-antd/src/api/request.ts）：
    /// <code>
    /// api.upload('/admin/upload/file', formData)   // Content-Type 由浏览器自动带 boundary
    /// </code>
    /// 注意：框架**不存在** <c>api.postForm</c>，历史上该引用是错误文案。
    /// </summary>
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
    public sealed class AllowMultipartAttribute : System.Attribute
    {
        /// <summary>理由（可选，写明为什么这个接口必须走 multipart）。</summary>
        public string? Reason { get; set; }

        public AllowMultipartAttribute() { }

        public AllowMultipartAttribute(string reason) => Reason = reason;
    }
}
