using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Routing;

namespace SB.Framework.WebApi.Extensions;

/// <summary>
/// 路由分层约定：把传统 <c>[controller]/[action]</c> 路由翻译成<b>规范小写路径</b>
/// （docs/API_REDESIGN_PLAN.md §1 / §3）。
///
/// <list type="table">
///   <item><term><c>/admin</c></term><description>管理面。默认 <c>JwtAdmin</c>（后台 token），
///     用户端 token 打不开（两套独立 Issuer/Audience/Key，见 JwtSetup）。</description></item>
///   <item><term><c>/api</c></term><description>用户端 H5 / App / 第三方。默认 <c>JwtApp</c>。</description></item>
/// </list>
///
/// 约定：
/// <code>
/// GET      /admin/member/list       ← [HttpGet]  List
/// GET      /admin/member/detail     ← [HttpGet]  Detail
/// POST     /admin/member/add        ← [HttpPost] Add
/// POST     /admin/member/edit       ← [HttpPost] Edit
/// DELETE   /admin/member/del/{id}   ← [HttpDelete] Del(int id)
/// </code>
/// HTTP 动词以 action 上显式标注的 <c>[HttpGet]/[HttpPost]/…</c> 为准；缺省时按动作名推断。
/// 控制器名 = 资源名（去掉 Controller 后缀、小写），动作名 = 动作（小写）——没有第二种写法，
/// 因此 AI 与前端调用点都可以机械校验。
///
/// 显式写绝对路由（<c>/</c> 或 <c>~/</c> 开头）的控制器/动作<b>完全跳过</b>，保持作者原意。
/// </summary>
public class RestfulRouteConvention : IApplicationModelConvention
{
    private readonly HashSet<Assembly> _assemblies;

    public RestfulRouteConvention(IEnumerable<Assembly> assemblies)
    {
        _assemblies = new HashSet<Assembly>(assemblies);
    }

    public void Apply(ApplicationModel application)
    {
        foreach (var controller in application.Controllers)
        {
            if (!_assemblies.Contains(controller.ControllerType.Assembly))
                continue;
            if (HasAbsoluteRoute(controller.Selectors))
                continue;

            var resource = controller.ControllerName;
            if (resource.EndsWith("Controller", StringComparison.OrdinalIgnoreCase))
                resource = resource[..^"Controller".Length];
            resource = resource.ToLowerInvariant();

            var area = ResolveArea(controller);

            foreach (var action in controller.Actions)
            {
                foreach (var selector in action.Selectors)
                {
                    var tpl = selector.AttributeRouteModel?.Template;

                    // 动作级绝对路由 → 保持原样
                    if (tpl != null && IsAbsolute(tpl))
                        continue;

                    // 动作级「固定相对路径」（不含占位符）→ 视为 /面/固定路径
                    string template;
                    if (!string.IsNullOrWhiteSpace(tpl) && !ContainsPlaceholder(tpl))
                    {
                        template = $"{area}/{tpl.Trim('/')}";
                    }
                    else
                    {
                        template = $"{area}/{resource}/{action.ActionName.ToLowerInvariant()}";
                    }

                    selector.AttributeRouteModel = new AttributeRouteModel(new RouteAttribute(template));

                    // 没有显式 [HttpXxx] 时按动作名推断动词（Selectors 的 ActionConstraints 只读，
                    // 只能往集合里 Add，不能整体赋值）
                    if (selector.ActionConstraints.Count == 0)
                    {
                        selector.ActionConstraints.Add(
                            new HttpMethodActionConstraint(new[] { InferVerb(action.ActionName) }));
                    }
                }
            }
        }
    }

    private static bool HasAbsoluteRoute(IList<SelectorModel> selectors)
        => selectors.Any(s => s.AttributeRouteModel?.Template is { } t && IsAbsolute(t));

    private static bool IsAbsolute(string tpl)
        => tpl.StartsWith('/') || tpl.StartsWith("~/" );

    private static bool ContainsPlaceholder(string tpl)
        => tpl.Contains('[', StringComparison.Ordinal);

    /// <summary>
    /// 面判定：控制器级 <c>[Authorize(AuthenticationSchemes = "JwtApp")]</c> → /api，其余 → /admin。
    /// </summary>
    private static string ResolveArea(ControllerModel controller)
    {
        foreach (var attr in controller.Attributes.OfType<AuthorizeAttribute>())
        {
            if (string.Equals(attr.AuthenticationSchemes?.Trim(), AuthSchemes.JwtApp,
                    StringComparison.OrdinalIgnoreCase))
                return "api";
        }
        return "admin";
    }

    /// <summary>
    /// 缺省动词推断：删除类 → DELETE，变更类 → POST，其余 → GET。
    /// （显式 [HttpXxx] 永远优先，本方法只在两者都没有时兜底。）
    /// </summary>
    private static string InferVerb(string actionName)
    {
        var a = actionName.ToLowerInvariant();
        if (a.StartsWith("del") || a.StartsWith("remove") || a.StartsWith("kick"))
            return "DELETE";
        if (a.StartsWith("add") || a.StartsWith("create") || a.StartsWith("set") || a.StartsWith("update")
            || a.StartsWith("save") || a.StartsWith("edit") || a.StartsWith("reset") || a.StartsWith("bind")
            || a.StartsWith("unbind") || a.StartsWith("change") || a.StartsWith("logout"))
            return "POST";
        return "GET";
    }
}

/// <summary>
/// 认证方案名常量 —— 两套鉴权严格隔离，<b>token 不可跨面使用</b>
/// （docs/API_REDESIGN_PLAN.md §3）。
/// </summary>
public static class AuthSchemes
{
    /// <summary>管理面（/admin）：后台管理员 token</summary>
    public const string JwtAdmin = "JwtAdmin";

    /// <summary>用户面（/api）：H5 / App / 第三方用户 token</summary>
    public const string JwtApp = "JwtApp";
}
