# API 通信标准（RESTful，AI 强约束）

> 本文档是**唯一权威**的接口通信规范，对应 [API_REDESIGN_PLAN.md](./API_REDESIGN_PLAN.md) 的落地结果。
> 旧的 `AI_FIRST_API_STANDARD.md` 已作废（那份的 `[FromForm]` + form-urlencoded 方向已被反转）。
>
> 一句话：**业务接口 = JSON 进 / 裸数据出 / 失败 ProblemDetails**；前端只有 6 个方法可用。

---

## 1. 路由分层

| 前缀 | 面向 | 鉴权方案 | token 能否跨面 |
|---|---|---|---|
| `/admin` | 管理后台（web-antd） | `JwtAdmin` | 否 |
| `/api` | 用户端 H5 / App / 第三方 | `JwtApp` | 否 |

两者都是数据 API，与 HTML 呈现层无关。

**路径直接写在控制器上**（显式声明，没有人再替你"推导"）：

```csharp
[ApiController, Authorize(Policy = AuthSchemes.JwtAdmin), Route("admin/member")]
public class MemberController : Controller
{
    [HttpGet("list")]   public PagedResult<object> List(...)   // GET  /admin/member/list
    [HttpGet("detail")] public Member Detail(int id)           // GET  /admin/member/detail
    [HttpPost("add")]   public Member Add([FromBody] ...)      // POST /admin/member/add
    [HttpDelete("del")] public void Del([FromQuery] int id)    // DELETE /admin/member/del?id=1
}
```

约定（保持 AI 可机械校验）：

- 类路由 = `admin/<控制器名去 Controller 后小写>`，或 `api`（用户面）。
- 动作路由 = `<动作名小写>`；动词用 `[HttpGet/Post/Put/Patch/Delete]`。
- 写错路径编译不会报错、只会运行 404，所以**新增 action 时照抄上面四行**。
- 已在控制器/动作上写绝对路由的（`/` 或 `~/` 开头）保持原样，如 `/api/BackupReceive/Upload`。

> 为什么不用运行时约定（`IApplicationModelConvention`）：它到 **Adapters** 阶段才执行，
> 而 `[ApiController]` 的属性路由校验在 **Provider** 阶段就已完成 —— 晚到的约定救不回来，
> 启动会直接抛 `Action ... does not have an attribute route`。显式声明没有这个时序坑。

## 2. HTTP 语义

| 动作 | 方法 | 参数位置 | 成功响应 |
|---|---|---|---|
| 查询 | `GET` | query | 裸数据 / `PagedResult<T>` |
| 创建 / 动作 | `POST` | JSON body | 裸数据，或 204 |
| 全量替换 | `PUT` | JSON body | 裸数据，或 204 |
| 部分更新 | `PATCH` | JSON body | 裸数据，或 204 |
| 删除 | `DELETE` | **query**（不带 body） | **204** |
| 文件上传 | `POST` | `multipart/form-data` | 裸数据 |

**状态码**：成功 200/201/204；失败一律 4xx（业务失败也用 4xx，**不再** `200 + code:-1`），500 只留给真正的系统故障。
`401/403/415/422/429` 全部带 ProblemDetails 响应体。

## 3. Content-Type 唯一化

| 场景 | Content-Type | 后端绑定 |
|---|---|---|
| 业务接口（默认） | `application/json; charset=utf-8` | `[FromBody]` + 类型化 DTO |
| 文件上传 | `multipart/form-data`（字段名固定 `file`） | `IFormFile` + `[AllowMultipart]` |
| 查询 | URL query | `[FromQuery]` |

**`application/x-www-form-urlencoded` 已彻底废除。** 历史上它是「AI 写成 JSON、后端等表单」这类错的总根源。

## 4. 结果模型

### 4.1 成功：裸数据，不套信封

```csharp
// ✗ 旧
public Result List(...) => Result.Page(items, total);
// ✓ 新
public PagedResult<MemberDto> List([FromQuery] MemberQuery q) => ...;
```

分页统一 `PagedResult<T>`：`{ items, total, page, pageSize, nextCursor? }`。
`Result` 类型已被**删除**，分析器 SB0004 会拦住任何残留用法。

### 4.2 失败：`throw ApiException` → ProblemDetails

```csharp
throw new ApiException(ApiCodes.Conflict, "用户名已存在", StatusCodes.Status409Conflict);
// 或语义化快捷构造
throw ApiException.NotFound("成员不存在");
throw ApiException.Validation("用户名不能为空");
```

**controller / service 一律不手写错误响应体**（不准 `StatusCode(400, ...)`、不准 `new { code = -1 }`）。
由 `GlobalExceptionMiddleware` 唯一映射：

```json
{
  "type": "https://httpstatuses.io/409",
  "title": "冲突",
  "status": 409,
  "detail": "用户名已存在",
  "code": "CONFLICT",
  "traceId": "00-4bf92f...-01",
  "instance": "/admin/member/add",
  "timestamp": "2026-12-08T10:00:00Z"
}
```

- `detail` 面向用户（中文，前端直接展示）
- `code` 面向程序（见 `SB.Framework.Models/ApiCodes.cs`，稳定枚举，**前端分支只看它**）

## 5. AI 强约束（编译期 / 运行时 / CI）

| # | 机制 | 拦截点 | 拦住的错 |
|---|---|---|---|
| 1 | 前端只有 `api.get/post/put/patch/del/upload` 六个入口（`apps/web-antd/src/api/request.ts`），无 `api.raw`、无 `api.postForm` | TS 类型 | 选错方法、手写 axios/fetch |
| 2 | 分析器 **SB0003**：`[FromForm]` 必须配 `[AllowMultipart]` + `IFormFile` | 编译期 Error | 后端绑错载体 |
| 3 | 分析器 **SB0004**：禁止已删除的 `Result` | 编译期 Error | 残留旧契约 |
| 4 | Content-Type 守卫（`ContentTypeGuardFilter`）→ **415** | 运行时 | JSON 发到表单口 / 反之（不再静默绑 null） |
| 5 | 错误处理单点化：状态码 → ProblemDetails 只在 `GlobalExceptionMiddleware` 一处 | 架构 | 重复 toast、分支混乱 |

## 6. 前端写法（唯一正解）

```ts
import { api } from '#/api/request';

// 查询
const list = await api.get<PagedResult<Member>>('/admin/member/list', { params: { page: 1 } });
// 创建 / 动作（JSON）
await api.post('/admin/member/add', { username, password });
// 全量替换 / 部分更新
await api.put(`/admin/member/edit`, member);
await api.patch(`/admin/member/edit`, { name });
// 删除（id 走 query）
await api.del('/admin/member/del', { params: { id } });
// 上传
const form = new FormData();
form.append('file', file);
await api.upload('/admin/upload/direct', form);
```

请求选项：`{ quiet, silent, timeout, signal, headers }`。
- `quiet`：不弹 loading / 成功提示（GET 默认）。
- `silent`：连错误提示也不弹，调用方自己 `try/catch`。
- 失败统一抛 `ApiError`（`status` / `code` / `problem`）。
- **不要再配套写 `message.success` / `message.error`**，会双弹。

## 7. 鉴权与在线踢人

- `JwtAdmin` / `JwtApp` 两套独立 Issuer / Audience / Key，**token 不可跨面使用**。
- 用户面（`/api`）单点登录：同账号只允许一个有效会话，新登录顶掉旧登录。
  - 会话表 `SB_AppLoginSession`（DB 为主存储）+ `ICacheService` 加速层（TTL = token 剩余有效期）。
  - 校验链：签名/过期 → 会话 `Jti` 比对 → `Member.TokenVersion` 兜底。
  - 踢人：`DELETE /admin/session/revoke?memberId=1`（先写 DB 再删缓存）。
  - 查询：`GET /admin/session/detail?memberId=1`。

## 8. 开发调试万能 Key

`AppSettings:DevAccessKey` 非空 **且** `ASPNETCORE_ENVIRONMENT != Production` 时生效：

```bash
curl -H "X-Dev-Key: dev-xxxx" http://localhost:6010/admin/member/list
```

命中即注入超管身份，旁路 JWT / 限流 / 审计。启用时启动日志打 `WARN`。

## 9. 访问链接与端口

`AppSettings:ServerUrl` 配了就直接用它拼绝对 URL（静态资源 / 回调），不再做任何 header 解析；
否则走 `X-Forwarded-Host` / `X-Forwarded-Port`（nginx 模板已改为传 `$http_host` + 两个转发头，
并只信任 `AppSettings:ForwardedHeaders:KnownProxies` 里声明的代理）。
