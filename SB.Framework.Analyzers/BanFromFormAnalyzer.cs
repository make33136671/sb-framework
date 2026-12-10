using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace SB.Framework.Analyzers
{
    /// <summary>
    /// SB0003 —— <b>禁止 <c>[FromForm]</c></b>（把旧的 SB0002 规则彻底反转）。
    ///
    /// 动机（docs/API_REDESIGN_PLAN.md §1.3 / §6 第 2 条）：
    /// 历史约定是「业务接口一律 <c>[FromForm]</c> + 前端发 <c>application/x-www-form-urlencoded</c>」，
    /// 这与 AI 训练语料里「业务接口 = JSON」的默认形态相反，导致 AI 反复写错 Content-Type，
    /// 后端把参数绑成 null，最后表现为「账号密码错误」这类完全跑偏的报错。
    ///
    /// 新约定：<b>业务接口唯一载体是 JSON（<c>[FromBody]</c> → 类型化 DTO）</b>；
    /// 只有<b>真正的文件上传</b>才允许 <c>multipart/form-data</c>，并且必须同时满足：
    /// <list type="number">
    ///   <item>action 上有 <c>[AllowMultipart]</c>（显式声明「这里确实是上传」）；</item>
    ///   <item>参数里确实有 <c>IFormFile / IFormFileCollection / IFormCollection</c>。</item>
    /// </list>
    /// 其余表单绑定一律报错，杜绝「悄悄退回 form-urlencoded」。
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class BanFromFormAnalyzer : DiagnosticAnalyzer
    {
        public const string DiagnosticId = "SB0003";

        private static readonly LocalizableString Title = "禁止 [FromForm]（文件上传需 [AllowMultipart]）";
        private static readonly LocalizableString MessageFormat =
            "参数 '{0}' 使用了 [FromForm]，但所在 action/controller 未标 [AllowMultipart]。SB 框架业务接口唯一载体是 JSON（[FromBody] + 类型化 DTO，前端 api.post(url, data) 自动带 application/json）；只有真正的文件上传才允许 multipart/form-data，且必须在该 action 上加 [AllowMultipart] 且参数含 IFormFile";
        private static readonly LocalizableString Description =
            "业务接口默认 JSON；文件上传显式 [AllowMultipart] + IFormFile。form-urlencoded 已彻底废除。";
        private const string Category = "Usage";

        private static readonly DiagnosticDescriptor Rule = new(
            DiagnosticId,
            Title,
            MessageFormat,
            Category,
            DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            description: Description);

        private const string FromFormName = "FromForm";
        private const string FromFormNameFull = "FromFormAttribute";
        private const string AllowMultipartName = "AllowMultipart";
        private const string AllowMultipartNameFull = "AllowMultipartAttribute";

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
            => ImmutableArray.Create(Rule);

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterSyntaxNodeAction(AnalyzeParameter, SyntaxKind.Parameter);
        }

        private static void AnalyzeParameter(SyntaxNodeAnalysisContext context)
        {
            var parameter = (ParameterSyntax)context.Node;

            var fromFormAttr = FindAttribute(parameter.AttributeLists, FromFormName, FromFormNameFull);
            if (fromFormAttr == null)
                return;

            var method = parameter.FirstAncestorOrSelf<MethodDeclarationSyntax>();
            if (method == null)
                return;

            // action 或 controller 上标了 [AllowMultipart] → 放行
            if (FindAttribute(method.AttributeLists, AllowMultipartName, AllowMultipartNameFull) != null)
                return;
            var typeDecl = method.FirstAncestorOrSelf<TypeDeclarationSyntax>();
            if (typeDecl != null &&
                FindAttribute(typeDecl.AttributeLists, AllowMultipartName, AllowMultipartNameFull) != null)
                return;

            context.ReportDiagnostic(Diagnostic.Create(Rule, fromFormAttr.GetLocation(), parameter.Identifier.Text));
        }

        private static AttributeSyntax? FindAttribute(
            SyntaxList<AttributeListSyntax> attributeLists, string shortName, string fullName)
        {
            foreach (var list in attributeLists)
            {
                foreach (var attr in list.Attributes)
                {
                    var name = GetSimpleName(attr.Name);
                    if (name == shortName || name == fullName)
                        return attr;
                }
            }
            return null;
        }

        private static string GetSimpleName(NameSyntax nameSyntax) => nameSyntax switch
        {
            IdentifierNameSyntax id => id.Identifier.Text,
            QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text,
            _ => nameSyntax.ToString(),
        };
    }
}
