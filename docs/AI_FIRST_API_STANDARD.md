# ~~AI-First 通信标准（草案 v1）~~ —— **已作废，见 [API_STANDARD.md](./API_STANDARD.md)**

> ⚠️ 本文仅为历史记录。其中的「`[FromForm]` 为默认载体」「`api.postForm`」等说法**全部失效**：
> 重构后业务接口唯一载体是 JSON，`application/x-www-form-urlencoded` 已废除，
> 权威规范见 [API_STANDARD.md](./API_STANDARD.md)，改造方案见 [API_REDESIGN_PLAN.md](./API_REDESIGN_PLAN.md)。
> 勿再按本文编码。

---


> 目标：让 AI 写接口时**没有第二种可猜的写法**。判据不是「文档写清楚」，而是
> **AI 写错就编译不过、或第一次请求就 4xx**，绝不允许静默半对半错。

背景：AI 反复把 form-urlencoded 写成 FormData / JSON，根因不是规范缺失，而是
**单边约束**——后端有编译期铁律，前端只有散文描述，且描述里引用了不存在的 `api.postForm`。

---

## 0. 现状事实（2026-12 实测，供决策与验收对照）

| 项 | 实测值 |
|---|---|
| 后端 `[FromForm]` | **177 处**（16 个 Controller） |
| 其中真·文件上传 action | **9 个**（`IFormFile`），必须保留 multipart |
| 可转 JSON 的 `[FromForm]` | **≈165 处** |
| `[FromBody]` | 13 处，仅 `SetupController` |
| `Result` 调用 | 546 处（Fail 324 / Success 196 / Page 26） |
| 后端强制机制 | `BanFromBodyAnalyzer`（SB0002），**编译期 Error** ✅ |
| 前端强制机制 | 仅 `web-antd` 有 urlencoded 强制；其余 4 个 app **无** ❌ |
| `api.postForm` | **不存在**（分析器文案却指向它，AI 必然猜错） |
| 前端业务调用点 | `web-antd` **167 个** |
| 其余 4 个 app | 仅 demo/空壳（views≤3），**无业务调用** |
| 重复 toast bug | 状态码拦截器 + `api.request` 各弹一次（500 等带 `Result` 体时双弹） |

> **结论：改造面只有 `web-antd` + 后端，不需要重写 5 个 app。**

---

## 1. 三条铁律

### 铁律一：一个入口，没有第二种写法
前端**只有一个**业务调用函数，不允许「按传法选函数」（`api.post` / `api.postForm` / `api.postJSON`
这种设计等于给 AI 出选择题，必然选错）。

```ts
api.post<T>(url, params)              // 唯一业务入口：JSON
api.upload<T>(url, { file, ...rest }) // 唯一上传入口：multipart
api.get<T>(url, params)               // 查询
```

参数形态由**函数**决定，不由调用方决定；**文件上传之外的任何接口都不允许手写 `new FormData()`**。

### 铁律二：契约可执行，不靠散文
后端从 action 反射生成 `api-contract.json`（含 method / path / contentType / 参数名与类型），
前端 CI 校验：每个 `api.*` 调用点都必须在契约里存在、方法一致、参数名一致。
AI 写错接口名或参数名 → **CI 红**，不进 PR。

### 铁律三：错了要吵，不能静默
- 后端：action 期望 JSON 却收到 form，或反之 → **直接 415** 并返回明确文案，
  **禁止绑成 null 后报「密码错误」**（这是当前最坑 AI 的失败模式）。
- 前端：客户端**免疫**内容类型错误——统一由 `api.*` 设定，业务代码碰不到 header。

---

## 2. 传输层协议

### 2.1 内容类型分配（只有两种）

| 接口类型 | Content-Type | 后端绑定 | 典型 |
|---|---|---|---|
| 业务接口（默认） | `application/json; charset=utf-8` | `[FromBody]` DTO | 增删改查、登录、设置 |
| 文件上传 | `multipart/form-data` | `IFormFile` | 9 个上传 action |
| 查询 | URL query | `[FromQuery]` | 列表筛选、分页 |

**取消 `application/x-www-form-urlencoded` 作为业务接口载体。** 它是 AI 出错的源头，
且与 JSON 并存意味着「两种都合法」—— 有选择就会被选错。

### 2.2 文件上传的唯一形态
```csharp
[HttpPost("Upload")]
public Task<Result<UploadResult>> Upload([FromForm] string target, IFormFile file)
```
- 文件永远走 `multipart/form-data`，字段名固定 `file`
- **禁止**把业务数据塞进 form 字段做「半结构化的 JSON 字符串」
- 上传接口的业务参数一律走 query string 或单独小 DTO 字段，不用嵌套对象

### 2.3 HTTP 状态码职责（传输层，不含业务判定）

| 状态码 | 含义 | 谁来产生 |
|---|---|---|
| 200 | 请求已处理（业务成功**或**业务拒绝，见 2.5） | Controller |
| 400 | 请求体结构非法（JSON 解析失败、必填字段缺失） | 框架 |
| 401 | 未认证 / token 失效（**必须带响应体**） | 框架 |
| 403 | 已认证但无权限 | 框架 |
| 404 | 资源不存在 | 框架 |
| 415 | Content-Type 与 action 期望不符 | **框架（新）** |
| 429 | 限流 | 框架 |
| 500 | 系统故障（**绝不用于业务失败**） | 框架 |

### 2.4 响应体：`Result<T>` 泛型（取代 `object Data`）
```csharp
public sealed class Result<T>
{
    public int Code { get; init; }          // 0 = 成功，非 0 = 业务错误码
    public string Message { get; init; }    // 面向用户的中文文案
    public T? Data { get; init; }           // 强类型数据（不再 object）
    public string? TraceId { get; init; }   // 排障用
}
```
- **彻底移除** `Success(object data)` 与 `Success(string message, object data)` 的重载混淆
- 成功文案与数据在类型上分离，不再靠参数个数区分
- `Data` 为 null 时**保留字段**（去掉 `WhenWritingNull`），契约稳定

### 2.5 业务失败 vs 传输失败（决定性选择）
**业务失败仍返回 HTTP 200 + `code != 0`**，理由：
- 基座承载大量「业务不允许」（校验/状态机/权限/冲突），它们在 RESTful 里没有标准位置
- 一旦业务失败也用 4xx，会与 401 刷新 token、429 重试策略抢同一维度
- 传输层状态码保持「只表示传输是否成立」，监控/网关语义干净

（若后续要真 RESTful，只需在框架层加一个可配置映射策略，**不动业务代码**。）

### 2.6 错误码分段
```
0        成功
1xxxx    通用（10001 参数校验失败 / 10002 未找到 / 10003 冲突 / 10004 不支持的操作）
2xxxx    认证与权限（20001 未登录 / 20002 无权限 / 20003 账号被禁用）
3xxxx    业务域（按模块分段，由派生项目自行分配）
50000    系统内部错误
```

---

## 3. 前端标准（`web-antd` 为准，其余 app 同步）

```ts
// api.post 只接受「可 JSON 序列化的扁平/嵌套对象」，类型层面禁止 FormData
type JsonParams = Record<string, unknown>;
api.post<T>(url: string, params?: JsonParams, opts?: ApiOptions): Promise<T>;
```

- 拦截器**不再**设置 urlencoded；只设 `application/json` 与 `Authorization`
- **单一错误出口**：只由 `api.request` 根据 `code` 弹 toast；移除 vben 状态码拦截器里重复弹窗
- 去掉 vben `defaultResponseInterceptor` 的 `code` 判定（由 `api.request` 统一处理），避免双判据

---

## 4. 强制机制清单（这是「让 AI 遵守」的全部依据）

| # | 机制 | 拦截点 | 覆盖的错误 |
|---|---|---|---|
| 1 | `SB0002` 分析器反转语义：默认要求 `[FromBody]`，`[FromForm]` 需显式 `[AllowMultipart]` + 含 `IFormFile` | 编译期 | 后端传法写错 |
| 2 | `api.post` 的 TS 类型拒绝 `FormData` / 拒绝非 JSON 类型 | 编译期 | AI 前端传法写错 |
| 3 | **新增分析器**：Controller 内出现 `new FormData()` / 手写 axios | 编译期（前端 lint） | AI 绕过入口函数 |
| 4 | Content-Type 守卫中间件 → 415 | 运行时（开发环境必开） | 前后端不一致 |
| 5 | `api-contract.json` 生成 + CI 比对 | CI | 接口名/参数名漂移 |
| 6 | 契约测试：生成器自动针对每个 action 发错 Content-Type，断言 415 | CI | 守卫失效 |

---

## 5. 分期与验收

**P1 · 契约类型化（低破坏）**
- `Result<T>` 泛型、错误码枚举、401 补响应体、去 `WhenWritingNull`
- 5 个 app 拦截器统一 + 修双 toast
- 验收：后端全解决方案编译通过；`web-antd` build 通过；现有页面手测登录/列表/上传

**P2 · 传输层切换**
- 165 处 `[FromForm]` → `[FromBody]` + DTO
- 9 处上传保留 multipart 并标 `[AllowMultipart]`
- SB0002 语义反转 + 415 守卫 + 契约生成器
- 验收：`api-contract.json` 全量生成；错 Content-Type 全量断言 415

**P3 · CI 硬化**
- 契约校验与 lint 进流水线，PR 不过不能合

---

## 6. 回滚
每个阶段独立提交、独立可回滚。P2 涉及 165 处签名变更，建议按 Controller 分批提交
（`AppController` 17 处最大，单独一批），便于二分定位。
