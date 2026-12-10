using FreeSql.DataAnnotations;

namespace SB.Framework.Models;

/// <summary>
/// 用户面登录会话（docs/API_REDESIGN_PLAN.md §3.5）。
///
/// JWT 是自包含无状态令牌，服务端无法真正撤销已签发的 token，因此引入<b>服务端会话</b>：
/// 「同账号全平台只允许一个有效会话」（方案①单点登录），踢人 = 让该账号当前会话失效。
///
/// 判定链（命中任一层即拒绝）：
/// <list type="number">
///   <item>签名 / 过期校验（框架内置，无状态）；</item>
///   <item><b>本表</b>：该账号当前有效会话的 <see cref="Jti"/> 是否就是本次 token（单点登录主判定）；</item>
///   <item><see cref="Member.TokenVersion"/>：账号级硬失效兜底，防止会话表被误清导致旧 token 复活。</item>
/// </list>
///
/// 存储：DB 为<b>主存储</b>（重启不丢、多实例一致、可审计），<c>ICacheService</c> 只做加速层，
/// 缓存过期时间 = token 剩余有效期；踢人时「先写 DB、再删缓存」。
/// </summary>
[Table(Name = "SB_AppLoginSession")]
public class AppLoginSession : IEntity
{
    [Column(Name = "Id", IsPrimary = true, IsIdentity = true)]
    public int Id { get; set; }

    /// <summary>
    /// 归属会员（<b>唯一键</b>：一个账号只保留一条有效会话记录）
    /// </summary>
    // 5e9475285c424fdd8bc1552f4e00Ff086bcf6b21767b5f55514867e5540e5199Ff09Ff1b5efa886865f6 FreeSql 81ea52a8540c6b655217Ff0c4e0d4f9d8d566570636e5e93552f4e007d225f15
    [Column(Name = "MemberId")]
    public int MemberId { get; set; }

    /// <summary>
    /// 当前有效 token 的 jti（签发/登录时覆盖）。不可预测，用 Guid.NewGuid()。
    /// </summary>
    [Column(Name = "Jti", StringLength = 64)]
    public string Jti { get; set; } = "";

    /// <summary>
    /// 账号当前的 token 版本号，须与 <see cref="Member.TokenVersion"/> 一致
    /// </summary>
    [Column(Name = "TokenVersion")]
    public int TokenVersion { get; set; }

    /// <summary>
    /// 登录 IP（展示「在哪登录的」，便于判断是否异常）
    /// </summary>
    [Column(Name = "Ip", StringLength = 64)]
    public string Ip { get; set; } = "";

    /// <summary>
    /// User-Agent（展示登录设备类型）
    /// </summary>
    [Column(Name = "UserAgent", StringLength = 512, IsNullable = true)]
    public string? UserAgent { get; set; }

    /// <summary>
    /// 会话建立时间（UTC）
    /// </summary>
    [Column(Name = "CreatedAt", InsertValueSql = "now()")]
    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// 最后活跃时间（UTC）。节流更新，默认 60s 一次，在线判定用。
    /// </summary>
    [Column(Name = "LastSeenAt")]
    public DateTime LastSeenAt { get; set; }

    /// <summary>
    /// token 过期时间（UTC）。缓存 TTL 与此对齐，避免「永不过期」泄漏。
    /// </summary>
    [Column(Name = "ExpiresAt")]
    public DateTime ExpiresAt { get; set; }

    /// <summary>
    /// 吊销时间（UTC），非空即已踢下线
    /// </summary>
    [Column(Name = "RevokedAt", IsNullable = true)]
    public DateTime? RevokedAt { get; set; }

    /// <summary>
    /// 吊销原因：KickedByAdmin / ReplacedByNewLogin / Logout / PasswordChanged …
    /// </summary>
    [Column(Name = "RevokeReason", StringLength = 64, IsNullable = true)]
    public string? RevokeReason { get; set; }

    /// <summary>
    /// 吊销操作人（管理员用户名），用于审计「谁在什么时候踢了谁」
    /// </summary>
    [Column(Name = "RevokedBy", StringLength = 64, IsNullable = true)]
    public string? RevokedBy { get; set; }

    /// <summary>
    /// 该会话在给定时刻是否仍然有效（未吊销且未过期）。
    /// 判定时刻<b>由调用方传入</b>：Models 层不依赖 SB.Framework.Core 的 AppTime，
    /// 也避免直接读时钟导致 SB0001。
    /// </summary>
    public bool IsActiveAt(DateTime utcNow) => RevokedAt is null && ExpiresAt > utcNow;
}

/// <summary>
/// 会话吊销原因枚举值（字符串写入 <see cref="AppLoginSession.RevokeReason"/>）
/// </summary>
public static class SessionRevokeReason
{
    /// <summary>管理员手动踢下线</summary>
    public const string KickedByAdmin = "KickedByAdmin";
    /// <summary>同账号新登录顶掉旧会话</summary>
    public const string ReplacedByNewLogin = "ReplacedByNewLogin";
    /// <summary>本人主动退出</summary>
    public const string Logout = "Logout";
    /// <summary>修改密码 / 账号状态变更导致的强制下线</summary>
    public const string SecurityChange = "SecurityChange";
}
