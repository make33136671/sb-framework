using FreeSql.DataAnnotations;

namespace SB.Framework.Models;

/// <summary>
/// 管理员 token 黑名单 —— 「退出登录即失效」的服务端撤销记录。
///
/// JWT 是自包含无状态令牌，服务端无法真正撤销已签发的 token，因此退出登录时
/// 把该 token 的摘要写入本表；<c>JwtSetup</c> 的 JwtAdmin 校验链在
/// <c>OnTokenValidated</c> 阶段查表（可带缓存），命中即 <c>context.Fail()</c>。
///
/// 存 <b>SHA256(token) 十六进制摘要</b> 而非明文：数据库泄露时不直接暴露可用凭据。
/// <see cref="ExpiresAt"/> = 该 token 的过期时间（UTC）：过期后 token 本就无效，
/// 记录可被定期清理（当前未做清理任务，仅用于标记可清理范围与缓存 TTL 对齐）。
///
/// 存储：DB 为<b>主存储</b>（重启不丢、多实例一致），<c>ICacheService</c> 只做加速层
/// （缓存禁用/故障时退化为每次查库，功能正确）。
/// </summary>
[Table(Name = "SB_AdminTokenBlacklist")]
public class AdminTokenBlacklist : IEntity
{
    [Column(Name = "Id", IsPrimary = true, IsIdentity = true)]
    public int Id { get; set; }

    /// <summary>
    /// SHA256(token) 的十六进制小写串（64 字符），<b>唯一索引</b>。
    /// </summary>
    [Column(Name = "TokenHash", StringLength = 64)]
    public string TokenHash { get; set; } = "";

    /// <summary>该 token 的过期时间（UTC）。过期后可清理；缓存 TTL 与此对齐。</summary>
    [Column(Name = "ExpiresAt")]
    public DateTime ExpiresAt { get; set; }

    /// <summary>写入时间（UTC）</summary>
    [Column(Name = "CreatedTime")]
    public DateTime CreatedTime { get; set; }
}
