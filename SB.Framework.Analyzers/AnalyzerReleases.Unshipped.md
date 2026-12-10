; Please read https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md
; Unshipped rules (rules not yet in a released package).

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SB0001 | Usage | Error | 禁止使用 DateTime.Now/Today/UtcNow，统一用 AppTime
SB0002 | Usage | Error | （已废弃）原「禁止 [FromBody]」规则随 API 重构反转，由 SB0003 取代
SB0003 | Usage | Error | 禁止 [FromForm]；文件上传须 [AllowMultipart] + IFormFile，业务接口一律 JSON
SB0004 | Usage | Error | 禁止使用已删除的 Result；成功返回类型化值，失败 throw ApiException
