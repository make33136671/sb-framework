# SB Framework API 重构方案（深入分析版）

> 目标：一次性、彻底地把「通信标准」推到 RESTful + AI 可强约束的形态。
> 本文档是唯一权威方案，取代之前的 `AI_FIRST_API_STANDARD.md`（那份缺 RESTful 设计，作废）。
> 覆盖你声明的 5 件事：① RESTful 协议 ② Result 完全重构 ③ /admin 与 /api 分层
> ④ 访问链接丢端口修复 ⑤ 万能访问 Key 恢复。

---

## 0. 已查实的现状（代码级，非估算）

| 维度 | 实测 |
|---|---|
| 后端 HTTP 方法 | `[HttpGet]` 100 处、`[HttpPost]` 113 处、**PUT/DELETE/PATCH = 0** |
| `Result` 调用 | 546 处（Fail 324 / Success 196 / Page 26），`Result.Data` 是 `object` |
| `[FromForm]` | 177 处，其中真上传（含 `IFormFile`）仅 **9 个 action**，其余 ≈165 处可转 JSON |
| `[FromBody]` | 13 处，全在 `SetupController` |
| 前端业务调用点 | 仅 `web-antd` 167 处；其余 4 个 app 是空壳（views≤3，无业务 API） |
| 前端入口 | `api.get / api.post / api.raw.post`；**`api.postForm` 不存在**（分析器文案误引） |
| 后端约束 | `BanFromBodyAnalyzer`(SB0002) 编译期 Error；前端无等价约束 |
| 路由前缀 | 无 `/admin` `/api` 分层，全走 `MapControllers` 默认路由 |

---

## 1. 传输层：严格 RESTful

### 1.1 资源命名
```
# 管理面（管理员登录后台）—— 前缀 /admin
GET    /admin/members                    # 列表（分页参数走 query）
POST   /admin/members                    # 新增
GET    /admin/members/{id}               # 详情
PUT    /admin/members/{id}               # 全量更新
PATCH  /admin/members/{id}               # 部分更新
DELETE /admin/members/{id}               # 删除
POST   /admin/members/{id}/disable       # 动作类（非资源状态转移，用子资源动词）

# 用户面（H5 / App）—— 前缀 /api
GET    /api/products
POST   /api/orders
...
```

### 1.2 HTTP 方法与状态码（严格语义）
| 方法 | 语义 | 现状 |
|---|---|---|
| GET | 读，幂等，无副作用 | ✅ 已有 |
| POST | 创建 / 动作 | ✅ 已有（但混入了大量更新/删除） |
| PUT | 全量替换 | ❌ 0 处，需新增 |
| PATCH | 部分更新 | ❌ 0 处，需新增 |
| DELETE | 删除 | ❌ 0 处，需新增 |

| 状态码 | 语义 | 谁产生 |
|---|---|---|
| 200 | 读取成功 / 动作成功（响应体带结果） | 业务 |
| 201 | 创建成功（`Location` 头带新资源 URL） | 业务 |
| 204 | 成功但无响应体（删除） | 业务 |
| 400 | 请求体结构非法 / 校验失败 | 框架 + 业务 |
| 401 | 未认证（**必须带 `ProblemDetails` 体**） | 框架 |
| 403 | 已认证但无权限 | 框架 |
| 404 | 资源不存在 | 框架 + 业务 |
| 409 | 资源状态冲突 | 业务 |
| 415 | Content-Type 与契约不符 | **框架（新增守卫）** |
| 422 | 语义校验失败（参数合法但业务不允许） | 业务 |
| 429 | 限流 | 框架 |
| 500 | 系统故障（**绝不用于业务失败**） | 框架 |

> 关键决定：**业务失败也用 4xx**（严格 RESTful）。这意味着不再用 `200 + code:-1` 表达业务错误。

### 1.3 Content-Type 唯一化（这是 AI 出错的总根源）
| 接口类型 | Content-Type | 后端绑定 |
|---|---|---|
| 业务接口（默认） | `application/json; charset=utf-8` | `[FromBody]` DTO |
| 文件上传 | `multipart/form-data`（字段名固定 `file`） | `IFormFile` |
| 查询 | URL query | `[FromQuery]` |

**彻底废除 `application/x-www-form-urlencoded` 作为业务载体。** JSON 是 AI 训练语料里的默认形态，
让 AI 写 JSON 是「顺应」，写 form-urlencoded 是「逆着」，所以才会反复错。

---

## 2. 结果模型：废弃 `Result`，完全重构

### 2.1 废弃理由（你的判断 + 代码佐证）
- `Result.Success(object data)` 与 `Result.Success(string message, object data)` 两个重载参数都是 `object`，
  靠「参数个数」区分「成功文案」和「数据」，196 处调用语义歧义。
- `Data` 是 `object` → 无类型契约，AI 拿不到返回结构，只能猜。
- `code` 无语义（只有 0 和 -1），前端无法分支。
- `WhenWritingNull` 让字段凭空消失，契约不稳定。

### 2.2 新模型：RESTful 下「成功不再套信封」

**成功：直接返回类型化资源 / DTO，不包 `{code,message,data}` 壳。**
```csharp
// 旧
public Result List(...) => Result.Page(items, total);
// 新
[HttpGet]
public async Task<PagedResult<MemberDto>> List([FromQuery] MemberQuery q) ...
```
分页统一为一个**强类型** `PagedResult<T>`（`items` + `total` + 可选 `nextCursor`）。

**失败：统一 RFC 7807 `ProblemDetails`**，由框架一个地方序列化，字段固定：
```json
{
  "type": "https://api.example.com/errors/validation",
  "title": "校验失败",
  "status": 422,
  "detail": "用户名已存在",
  "code": "MEMBER_USERNAME_TAKEN",     // 机器可读错误码（扩展字段）
  "traceId": "00-..."                  // 排障
}
```
- `detail` 面向用户（中文）；`code` 面向程序（稳定枚举字符串）；`title` 是简短类别。
- 业务代码只 `throw new ApiException(code, message, status)` 或返回 `Result<T>`（见 2.3），
  由**全局中间件**统一映射成 `ProblemDetails`。绝不允许 controller 手写 `StatusCode(xxx, ...)`。

### 2.3 迁移策略（彻底，不向后兼容，符合你「推倒重来」的取向）
- 删除 `SB.Framework.Models/Result.cs`，新增 `ApiResult<T>`（或直接让 action 返回裸 `T` + 异常走 ProblemDetails）。
- 546 处调用按 Controller 一次性改写（你已确认「一次性全改」，不分批）。
- 分析器新增：**禁止 controller action 返回 `Result`**（旧类型删掉后天然编译失败，再加一条 SB 规则给出迁移指引文案）。

---

## 3. 路由分层：/admin 与 /api

| 前缀 | 面向 | 鉴权方案 | 示例 |
|---|---|---|---|
| `/admin` | 管理后台（web-antd） | `JwtAdmin` + DevAccessKey（仅开发） | `/admin/members` |
| `/api` | 用户端 H5 / App / 第三方 | `JwtApp` + scoped API Key | `/api/orders` |

- 两者都是**数据 API 路由**，与 HTML 呈现层无关（呈现层由 nginx / 前端框架处理）。
- 实现：两个 `Controller` 命名空间 / 两个 `Route` 前缀，或 `[Route("admin/...")]` + `[Route("api/...")]`。
- 现有 27 个 Controller 全部归入 `/admin`（它们都是管理功能）；用户端 `/api` 目前无内容，属预留。
- **鉴权两套不混用（已确认）**：`/admin` 只认 `JwtAdmin`，`/api` 只认 `JwtApp`；
  两套独立的 `Issuer/Audience/Key`，**token 不可跨面使用**（拿后台 token 调用户接口必须 401）。
- 现有 `JwtApi` scheme 重命名为 `JwtApp`（服务于 `/api`）。

---

## 3.5 JwtApp 在线踢人（新需求）

### 3.5.1 为什么必须「模拟」
JWT 是**自包含无状态**令牌：签名与过期时间都写死在 token 里，服务端没有会话记录，
因此**无法真正撤销**已签发的 token。业界唯一可行做法是引入服务端状态：
**黑名单（denylist）** 或 **白名单（allowlist / token 版本号）**，在 `OnTokenValidated` 里多查一次。

### 3.5.2 现有基础与它的缺陷
`JwtSetup.cs` 的 `JwtApi` 已经有一段「伪单点登录」：
```csharp
string? token = cache.Get<string>(userIdStr);          // 无过期时间
if (token != null && token != appToken) context.Fail(); // 同账号换设备 → 旧 token 失效
else if (token == null) cache.Set(userIdStr, appToken);
```
它客观上具备「踢人」雏形，但有三个硬伤：

| 缺陷 | 后果 |
|---|---|
| 用 `IMemoryCache` | **重启即全部失效**，多实例不共享（Redis 部署下失效） |
| 无过期时间 | `Set` 不传 `expiration`，缓存条目永不淘汰，长期泄漏 |
| 与「踢人」混淆 | 它只能做到「新登录顶掉旧登录」，**没法主动踢人下线**，也没有可查的会话记录 |

### 3.5.3 新设计：会话表为准 + 黑名单补充

**核心：把「会话」显式持久化，黑名单只做补充。** 三层判定，命中任一层即拒绝：

```
① 签名/过期校验（框架内置，无状态）
② 会话有效性：同账号当前有效会话是否就是本次 token   ← 主判定（单点登录）
③ 黑名单：该 jti 是否被拉黑                          ← 补充，防止「删了会话又复活」
```

### 3.5.4 已确认口径：方案①（保留单点登录）

**同账号全平台只允许一个有效会话。** 踢人 = 让该账号的当前会话失效 → 该用户所有设备下线。

| 决策点 | 结论 |
|---|---|
| 是否多设备 | **否**。新登录即顶掉旧登录（现有行为不变） |
| 踢人粒度 | **按账号**，不按设备/`jti` |
| 在线列表 | 展示「该账号当前会话」（单条），不展示设备列表 |
| `DeviceId/DeviceName` | **不需要**，不建这些字段 |

**会话模型**（新增表 `AppLoginSession`，按 MemberId 唯一）：
| 字段 | 用途 |
|---|---|
| `MemberId` | 归属用户（**唯一键**，一个账号一条有效会话） |
| `Jti` | 当前有效 token 的 id，签发/登录时覆盖 |
| `Ip`, `UserAgent` | 展示「在哪登录的」，便于判断是否异常 |
| `CreatedAt`, `LastSeenAt` | 在线判定（`LastSeenAt` 超过 N 分钟视为离线） |
| `RevokedAt`, `RevokeReason` | 非空即已踢 |

**踢人接口**（管理面 `/admin`）：
```
GET    /admin/members/{id}/session     # 查该用户当前在线会话（有/无、IP、最后活跃）
DELETE /admin/members/{id}/session     # 踢掉该用户当前会话（账号级下线）
POST   /admin/members/{id}/logout      # 等价写法，语义更直白
```

**执行顺序（关键）**：踢人 = 先写 `RevokedAt` + 清 `Jti`（DB，持久）→ 再删缓存。**不能只删缓存**，
否则 Redis 一重启、或走 MemoryCache 时进程一重启，被踢的人又活了。

### 3.5.5 存储选型（必须修正现有缺陷）
| 层 | 选型 | 理由 |
|---|---|---|
| 主存储 | **DB（FreeSql）会话表** | 重启不丢、多实例一致、可审计 |
| 加速层 | **`ICacheService`（Redis/Memory 双实现）** | 避免每请求查库；框架已有抽象 |
| 缓存过期 | **必须 = token 剩余有效期** | 修掉现有「永不过期」泄漏 |
| 失效策略 | 踢人时 **DB 先写 + 缓存删除** | 保证持久 |

> 注意：现有代码用的是裸 `IMemoryCache`，**不是**框架自己的 `ICacheService`。
> 本次一并改为 `ICacheService`，这样 Redis 部署时踢人才能跨实例生效。

### 3.5.6 单点登录的具体校验逻辑
```csharp
// OnTokenValidated 中
var memberId = claims.FindFirstValue("Id");
var current = sessionStore.Get(memberId);          // ICacheService，miss 则查 DB 回填

if (current == null || current.RevokedAt != null)   // 无会话 / 已踢
    context.Fail("登录已失效，请重新登录");

if (current.Jti != tokenJti)                        // 别的设备登录过 → 顶掉
    context.Fail("账号已在其他设备登录");

sessionStore.TouchLastSeen(memberId);               // 节流更新，比如 60s 一次
```

### 3.5.7 性能与安全注意
- **每请求一次缓存查**：用 `ICacheService` 命中即不查库；miss 才回查 DB 并回填。
- **踢人后不能靠 token 自然过期**：必须显式失效，否则最长要等到 `JwtApi:Expires`（默认 120 分钟）才生效。
- **黑名单要带 TTL**：只存到该 token 原本的 `exp` 时刻，到期自动清理，避免无限增长。
- **`jti` 必须唯一且不可预测**：用 `Guid.NewGuid()`，不可用自增。
- **审计**：踢人操作写入审计（谁在什么时候踢了哪个用户的登录）。

### 3.5.8 兜底：账号级强制下线（与本方案天然契合）
在 `Member` 上增加 `TokenVersion`（int），签发时写入 claim，校验时比对。
改密码 / 封号 / 一键下线时 `TokenVersion++`，**所有旧 token 立即失效**。
在方案①下这条几乎零成本：本就是一个账号一个会话，`TokenVersion` 只是把「踢人」做成
不依赖会话表状态的硬失效，防止会话表被误清导致旧 token 复活。

---

## 4. 访问链接「丢端口」—— 根因已定位

### 4.1 根因（两条叠加）
1. **nginx 把端口从 Host 头里剥掉了**。`sb-docker-template/nginx/default.conf` 用
   `proxy_set_header Host $host;`，而 nginx 的 `$host` 变量**不含端口**（`$http_host` 才含端口）。
   于是应用收到的 `Host` 头是 `192.168.2.110`（无 `:9200`）。
2. **nginx 没传 `X-Forwarded-Host` / `X-Forwarded-Port`**（只传了 X-Real-IP / X-Forwarded-For / X-Forwarded-Proto）。
   `ExpandRequest.RequestHostWithScheme()` 拿不到 `X-Forwarded-Host`，退到 `Request.Host`，
   而 `Request.Host.Port` 因为上面第 1 条已经是 null → 拼出 `http://192.168.2.110`（端口丢失）。

### 4.2 修复设计（「声明式优先，header 兜底」）
新增一个权威配置 `PublicBaseUrl`（`appsettings` → `AppSettings.ServerUrl`），优先级最高：
```csharp
// 1. 声明式配置（你要求的兜底）：配了就直接用，不做任何 header 解析
if (!string.IsNullOrEmpty(AppGlobal.AppSettings.ServerUrl))
    return AppGlobal.AppSettings.ServerUrl.TrimEnd('/');

// 2. 否则走 ForwardedHeaders 中间件正确解析 X-Forwarded-*
```
同时修 nginx 模板：
```nginx
proxy_set_header Host              $http_host;      # 保留端口
proxy_set_header X-Forwarded-Host  $http_host;
proxy_set_header X-Forwarded-Port  $server_port;
```
并加 `UseForwardedHeaders`（限定 `KnownProxies` 只信内网 nginx/Cloudflare 段，防伪造）。

> 静态资源指向别的网站：同根因——资源 URL 用 `RequestHostWithScheme()` 拼的绝对地址丢了端口，
> 落成 `http://192.168.2.110/xxx` 而非 `http://192.168.2.110:9200/xxx`，端口一丢就撞到别的站点。

---

## 5. 万能访问 Key —— 恢复为「开发调试专用」

### 5.1 根因（为什么变复杂了）
原「万能 Key」是静态 `X-Master-Key` 字符串比对（配置里写一行就能用）。后来被
`SB.Feature.AccessToken` 的 `FullAccess`(god key) 取代，退化成了这套链条：
```
sk_ 提取 → sha256 查库 → 归属 Admin 账号必须存在且 Active → EnableFullAccess 开关
→ IP 白名单 → 单 key 速率限制 → 审计落库 → 过期(FullAccessMaxTtlDays=90 强制)
```
要拿到一个 god key，得先有活跃账号、再走签发流程、还要设过期、受限流，**调试时根本不「直接能用」**。

### 5.2 恢复设计（dev-only，默认关闭）
新增配置 `DevAccessKey`（默认空 = 关闭），恢复成「一行配置直接可用」：
```csharp
// 请求头 X-Dev-Key: <DevAccessKey> 或 Authorization: Bearer <DevAccessKey>
// 命中 → 直接注入 super admin 身份，旁路 JWT / scope / 限流 / 审计
```
- **默认关闭**（空字符串即禁用），开启时**启动日志打 WARN**「开发万能 Key 已启用，严禁用于生产」。
- 仅当 `ASPNETCORE_ENVIRONMENT != Production` 时生效（双保险，生产环境即使误配也无效）。
- 保留现有 `sk_` god key 机制不动（那是给 Agent/MCP 的正式能力），
  `DevAccessKey` 是另一条独立的、极简的调试通道。

---

## 6. AI 强约束（让 AI 只有一种写法）

| # | 机制 | 拦截点 | 覆盖的错 |
|---|---|---|---|
| 1 | 单一前端入口 `api.get/post/put/patch/del`，**禁止** `postForm`/手写 axios | 编译期（TS 类型 + lint） | AI 选错函数 |
| 2 | 后端分析器反转：默认 `[FromBody]`，`[FromForm]` 需 `[AllowMultipart]`+`IFormFile` | 编译期 | 后端传法写错 |
| 3 | Content-Type 守卫中间件 → 415（不再绑 null 报「密码错误」） | 运行时 | 前后端不一致 |
| 4 | OpenAPI 契约自动生成 + CI 比对（每个 `api.*` 调用点都要在契约里） | CI | 接口名/参数漂移 |
| 5 | 错误处理单点化：状态码 → ProblemDetails 的映射只在拦截器一处 | 架构 | 重复 toast / 分支混乱 |

---

## 7. 落地顺序（一次性全改，但按「可回滚的批次」提交）

1. **地基**：`PublicBaseUrl` + nginx 头修正 + `UseForwardedHeaders`（丢端口，独立可测）
2. **结果模型**：删 `Result` → `ProblemDetails` + 类型化返回 + 全局异常中间件重写
3. **路由与 RESTful**：/admin /api 分层 + PUT/DELETE/PATCH + 546 处调用 + 167 处前端调用重写
4. **鉴权双轨**：`JwtAdmin` / `JwtApp` 隔离（token 不跨面）
5. **JwtApp 踢人（方案①单点）**：`AppLoginSession` 会话表（MemberId 唯一）+ jti + 改 `ICacheService` + `TokenVersion` 兜底 + `GET/DELETE /admin/members/{id}/session`
6. **AI 约束**：单一入口 + 分析器反转 + 415 守卫 + OpenAPI 生成
7. **万能 Key**：`DevAccessKey` 恢复

> 每批独立编译通过 + 独立可回滚。你已确认「一次性全改」，故不做向后兼容、不保留旧 `Result`。
