using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Authorization;
using SB.Framework.Core;
using SB.Framework.Core.Middleware;
using SB.Framework.Core.Util;
using SB.Framework.Features;
using SB.Framework.WebApi.Middleware;
using Serilog;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Serilog.Formatting.Compact;
using System.Text.Json.Serialization;

namespace SB.Framework.WebApi.Extensions;

/// <summary>
/// 派生项目启动壳一键装配。Program.cs 调用 AddSbFramework() + UseSbFramework() 完成所有基座基础设施。
/// </summary>
public static class SbFrameworkExtensions
{
    /// <summary>
    /// 端点级兜底策略名：两套 JWT（JwtAdmin / JwtApp）任一通过即算已认证。
    /// 由 <c>MapControllers().RequireAuthorization(AnyJwtPolicy)</c> 使用。
    /// </summary>
    public const string AnyJwtPolicy = "AnyJwt";

    /// <summary>
    /// 冒烟检测模式：部署预检时由 deploy 流程用临时端口拉起本进程,只验证"新包能否正常启动"。
    /// 此模式下绝不触碰生产副作用——跳过 DB 迁移(SeedDatabase)、不启动后台任务系统,
    /// 只构建 Web 宿主 + 映射 /health 供探活。由环境变量 SB_SMOKE_TEST=1 触发。
    /// 见 docs/AI_Deploy_Resilience.md。
    /// </summary>
    public static bool IsSmokeTest =>
        string.Equals(Environment.GetEnvironmentVariable("SB_SMOKE_TEST"), "1", StringComparison.Ordinal);

    public static WebApplicationBuilder AddSbFramework(this WebApplicationBuilder builder)
    {
        var configuration = builder.Configuration;
        AppGlobal.AppSettings = configuration.Get<AppSettings>()!;
        var smoke = IsSmokeTest;

        ArchiveOldLogs();

        // 读取集中式日志配置
        var seqServerUrl = configuration["Serilog:Seq:ServerUrl"];
        var seqApiKey = configuration["Serilog:Seq:ApiKey"];
        bool useSeq = !string.IsNullOrWhiteSpace(seqServerUrl);

        // 日志默认配置：二选一模式
        // - 默认：本地文件（轻量，零配置即用）
        // - 配置了 Serilog:Seq:ServerUrl：切换到 Seq 集中式日志（专业，搜索/过滤/审计/告警）
        var loggerConfig = new LoggerConfiguration()
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
            .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
            .MinimumLevel.Override("System", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .Enrich.WithMachineName()
            .Enrich.WithThreadId();

        if (useSeq)
        {
            // 集中式模式：日志全部推送到 Seq
            // Seq 自带缓冲队列（Durable），网络不可用时落盘缓存，恢复后自动重发
            // 不会丢日志，也不会阻塞应用
            loggerConfig = loggerConfig.WriteTo.Seq(
                serverUrl: seqServerUrl!,
                apiKey: string.IsNullOrWhiteSpace(seqApiKey) ? null : seqApiKey,
                bufferBaseFilename: "logs/seq-buffer",
                batchPostingLimit: 1000,
                period: TimeSpan.FromSeconds(2));
        }
        else
        {
            // 本地文件模式：双文件结构（全量流水 + 错误专属）
            loggerConfig = loggerConfig
                // 全量流水：所有级别，按天滚动，单文件 50MB，保留 31 天
                .WriteTo.Async(wt => wt.File(
                    path: "logs/app-.ndjson",
                    rollingInterval: RollingInterval.Day,
                    rollOnFileSizeLimit: true,
                    fileSizeLimitBytes: 50 * 1024 * 1024,
                    retainedFileCountLimit: 31,
                    formatter: new CompactJsonFormatter()))
                // 错误专属：仅 Error + Fatal，便于快速定位严重问题
                .WriteTo.Async(wt => wt.File(
                    path: "logs/error-.ndjson",
                    rollingInterval: RollingInterval.Day,
                    rollOnFileSizeLimit: true,
                    fileSizeLimitBytes: 50 * 1024 * 1024,
                    retainedFileCountLimit: 31,
                    restrictedToMinimumLevel: LogEventLevel.Error,
                    formatter: new CompactJsonFormatter()));
        }

        // 配置文件可覆盖 MinimumLevel 等
        loggerConfig = loggerConfig.ReadFrom.Configuration(configuration);

        // Debug 模式下额外输出到控制台，方便本地开发调试
        if (AppGlobal.AppSettings?.Debug == true)
        {
            loggerConfig = loggerConfig.WriteTo.Console(
                outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}");
        }

        Log.Logger = loggerConfig.CreateLogger();
        builder.Host.UseSerilog();
        builder.Logging.ClearProviders();
        builder.Host.UseSystemd();

        builder.Services.AddSetupServices();

        // ★[F-1] 发现 + 黑名单过滤 —— 必须最早，后续所有扫描（[F-2/3/4] + SeedDatabase）都依赖它产出的 catalog
        var featureOptions = new FeatureScannerOptions
        {
            Disabled = configuration.GetSection("Features:Disabled").Get<string[]>() ?? Array.Empty<string>(),
            ProjectAssemblyName = configuration.GetValue<string>("ProjectAssemblyName"),
            // 单文件发布时派生项目显式传 SingleFilePublishAssemblies（§3.4）
        };
        FeatureRuntime.Catalog = FeatureScanner.Scan(featureOptions);
        var catalog = FeatureRuntime.Catalog;
        // 实例化清单 + 应用 EnabledByDefault + 拓扑排序（被禁的程序集已不在 catalog，这里只排已启用的）
        var modules = FeatureModuleActivator.ActivateAndSort(catalog, configuration);

        // ★[F-1b] 读核心模块黑名单 → 收集被禁模块 owned 类型与 Controller 全名，
        //   用于 [F-2] 跳过 Service 注册、[F-4] 从路由移除 Controller。
        var disabledModuleKeys = configuration.GetSection("Modules:Disabled").Get<string[]>()
            ?? Array.Empty<string>();
        var (bannedServiceTypes, bannedControllerNames) =
            ServiceSetup.CollectDisabledOwnedTypes(catalog, disabledModuleKeys);

        bool isInstalled = File.Exists(Path.Combine(
            builder.Environment.ContentRootPath, "installed.lock"));

        var featureCtx = new FeatureContext
        {
            Configuration = configuration,
            Environment = builder.Environment,
            IsInstalled = isInstalled,
            LoadedFeatures = modules,
            Logger = new SerilogLoggerFactory(Log.Logger).CreateLogger("Features"),
        };

        // 后台任务系统【无条件注册】IBackgroundTaskManager(仅依赖 ILogger,不依赖 IFreeSql):
        //   保证派生项目的 HostedService/Controller 在任何状态(未安装/冒烟)都能构造注入,
        //   DI 依赖图永远完整。任务【运行器】只在已安装且非冒烟时装配:
        //   未安装/冒烟 → 管理器在、无任务运行(BackgroundTaskHostedService 不装配,零副作用)。
        builder.Services.AddBackgroundTasks(runTasks: isInstalled && !smoke);

        if (isInstalled)
        {
            builder.Services.AddFreeSql(configuration);
            builder.Services.AddJwtAuthentication(configuration);
            // 用户面 token 签发器（接口在 Core，实现在 WebApi）：登录必须走它，才能保证
            // jti / TokenVersion / 会话表三者一致（docs/API_REDESIGN_PLAN.md §3.5）
            builder.Services.AddScoped<SB.Framework.Core.Authentication.IAppTokenIssuer, AppTokenIssuer>();

            // ▲[F-2] 业务服务注册：遍历 catalog.AllScanAssemblies，[AutoDependencyInjection] 自动扫
            //   （框架Services → 各feature(短名排序) → 项目程序集，后注册覆盖先注册）
            //   bannedServiceTypes 非空时跳过被禁模块声明的 Service/Provider 类型。
            builder.Services.AddBusinessServices(catalog, bannedServiceTypes);

            builder.Services.AddCacheService();
            builder.Services.AddEmailServices();
            // 通用电子表格读取(xlsx/xls/csv)——框架自注册接口绑定,业务层注入 ISpreadsheetReader 即用
            builder.Services.AddScoped<SB.Framework.Services.ISpreadsheetReader, SB.Framework.Services.NpoiSpreadsheetReader>();
            // 通用办公文档读取(Word docx/docm,及 txt/md)——业务层注入 IDocumentReader 即用
            builder.Services.AddScoped<SB.Framework.Services.IDocumentReader, SB.Framework.Services.NpoiDocumentReader>();
            // 随机名称生成(中文人名 / 生活服务备注名)——业务层注入 IRandomNameGenerator 即用
            builder.Services.AddSingleton<SB.Framework.Services.IRandomNameGenerator, SB.Framework.Services.RandomNameGenerator>();
            builder.Services.AddQdrantService(configuration);
            builder.Services.AddLoginRateLimiter();
            builder.Services.AddDatabaseHealthCheck(configuration);

            // ★[F-3] feature 自定义 DI 安装 + 强类型 Options 自动绑定（按拓扑序）
            foreach (var m in modules)
            {
                if (m.OptionsType is not null)
                    BindFeatureOptions(builder.Services, m.OptionsType,
                        configuration.GetSection($"Features:{m.FeatureName}"));
                m.ConfigureServices(builder.Services, featureCtx);   // 只做接口绑定等特例
            }
        }
        else
        {
            builder.Services.AddAuthentication();
            builder.Services.AddMemoryCache();
        }

        // 授权策略：为两套 JWT 方案各注册一个<显式>策略。
        // 踩坑：控制器上写 [Authorize(AuthenticationSchemes = "...")] 而不指定 Policy 时，
        // 授权中间件走的是「forward 选择」语义，会用一个空的 ClaimsPrincipal 覆盖
        // context.User（实测：认证后 isAuth=True，进入授权后变 False，接口一律 401）。
        // 显式策略会正确地使用该方案的认证结果。
        builder.Services.AddAuthorization(options =>
        {
            foreach (var scheme in new[] { AuthSchemes.JwtAdmin, AuthSchemes.JwtApp })
            {
                options.AddPolicy(scheme, policy => policy
                    .AddAuthenticationSchemes(scheme)
                    .RequireAuthenticatedUser());
            }

            // 端点级兜底策略（供 MapControllers().RequireAuthorization(AnyJwtPolicy) 使用）。
            // ⚠️ 用**具名策略**，不要指望 AuthorizationOptions.DefaultPolicy：
            // RequireAuthorization() 无参会在端点元数据里生成 policy="" 的 AuthorizeAttribute，
            // 实测那条空策略在本框架管线里没有真正拦住匿名请求（见 RequireAuthenticationMiddleware 注释）。
            options.AddPolicy(AnyJwtPolicy, policy => policy
                .AddAuthenticationSchemes(AuthSchemes.JwtAdmin, AuthSchemes.JwtApp)
                .RequireAuthenticatedUser());
        });

        builder.Services.AddCorsPolicy(configuration);
        // 反向代理头信任策略（X-Forwarded-Host / Port / Proto），修「访问链接丢端口」
        builder.Services.AddForwardedHeaders(configuration);
        builder.Services.AddSwaggerDoc();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddRazorPages();

        builder.Services.Configure<KestrelServerOptions>(o =>
            o.Limits.MaxRequestBodySize = 500L * 1024 * 1024);
        builder.Services.Configure<FormOptions>(o =>
            o.MultipartBodyLengthLimit = 500L * 1024 * 1024);

        var mvc = builder.Services.AddControllersWithViews(options =>
        {
            options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
            // ⚠️ 不要在这里加全局 AuthorizeFilter。
            // 实测：全局 AuthorizeFilter 会给每个 action 额外注入一条「空 policy」的
            // AuthorizeAttribute，端点元数据里就有两条（policy=JwtAdmin 与 policy=空），
            // 两条合并后反而会冲掉控制器上真正的策略。
            // 全站「默认需要认证」由这两层保证（见 UseSbFramework）：
            //   · RequireAuthenticationMiddleware：对 /admin、/api 前缀硬判，未认证直接 401
            //   · MapControllers().RequireAuthorization(AnyJwtPolicy)：端点级授权元数据
            // RESTful 路由分层（docs/API_REDESIGN_PLAN.md §1）：路径直接写在各控制器上
            // （[Route("admin/member")] + [HttpGet("list")]），不再依赖运行时约定。
            // 踩坑：IApplicationModelConvention 要到 Adapters 阶段才执行，而 [ApiController]
            // 的属性路由校验在 Provider 阶段已完成，晚到的约定救不回来（启动即抛
            // "does not have an attribute route"）；显式写路由没有这个时序问题。
            var excludeControllers = configuration.GetSection("ExcludeControllers").Get<string[]>();
            if (excludeControllers?.Length > 0)
                options.Conventions.Add(new ControllerExclusionConvention(excludeControllers));

            // 全局时间契约（[FromForm] urlencoded / [FromQuery] 走模型绑定，不经 System.Text.Json）：
            // 任何形态的时间串（带 Z / 带偏移 / 历史裸串）统一规范化为 Kind=Utc。
            // 必须插在集合最前：MVC 按顺序取第一个非 null 的 binder，内置 DateTime binder 要排在后面。
            options.ModelBinderProviders.Insert(0, new UtcDateTimeModelBinderProvider());
        }).AddJsonOptions(x =>
        {
            x.JsonSerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
            x.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
            // 全局时间契约（[FromBody] / 响应）：出 = 带 Z 的 ISO8601，进 = 规范化到 Kind=Utc。
            // 不加这条时 FreeSql 从 PG 读出的 Kind=Unspecified 会序列化成裸串 "2026-12-12T10:00:00"，
            // 前端 new Date() 按浏览器时区解析 → 北京/金边各自错位。
            x.JsonSerializerOptions.Converters.Add(new UtcDateTimeJsonConverter());
            x.JsonSerializerOptions.Converters.Add(new NullableUtcDateTimeJsonConverter());
        });
        // Content-Type 守卫：契约不符直接 415 + ProblemDetails，而不是把参数绑成 null
        // 让业务层误报「账号密码错误」（docs/API_REDESIGN_PLAN.md §6 第 3 条）
        mvc.AddContentTypeGuard();
        // 把 MVC 自带的错误响应（模型校验 / 415）统一成框架 ProblemDetails
        mvc.AddFrameworkProblemDetails();


        // 注册框架自身 WebApi 程序集中的控制器（SetupController / ManagerController 等）
        // AddControllersWithViews 默认只扫描入口程序集，必须显式添加框架程序集
        mvc.AddApplicationPart(typeof(SbFrameworkExtensions).Assembly);

        // ★[F-4] Controller 跨程序集发现：框架硬编码，不交插件。必须在 AddControllersWithViews 返回的
        //   mvcBuilder 上链式调用（AddApplicationPart 是 IMvcBuilder 扩展）。这是整个插件化最易塌、
        //   塌了就是"feature Controller 全 404 且无报错"的一环。
        foreach (var asm in catalog.FeatureAssemblies)
            mvc.AddApplicationPart(asm);

        // ★[F-4b] 从路由移除被禁模块的 Controller（按 FullName 匹配，空黑名单时 filter 内部早退无副作用）
        mvc.ConfigureApplicationPartManager(apm =>
            apm.FeatureProviders.Add(new DisabledModuleControllerFilter(bannedControllerNames)));


        AppTime.Initialize(configuration["TimeZone"]);
        return builder;
    }

    public static WebApplication UseSbFramework(this WebApplication app)
    {
        bool isInstalled = File.Exists(Path.Combine(
            app.Environment.ContentRootPath, "installed.lock"));
        var smoke = IsSmokeTest;

        // 必须最靠前：让后续所有环节（鉴权、日志、URL 拼接）看到的 Scheme/Host/IP
        // 都是外部客户端视角。信任范围由 AppSettings:ForwardedHeaders 限定，防伪造。
        app.UseForwardedHeadersSetup();

        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
            // 不挂 UseHttpsRedirection — saibo 所有派生项目部署模式都是 nginx 反代终结 TLS 后转 HTTP 给 .NET。
            // 反代场景下 .NET 看到的请求永远是 HTTP,UseHttpsRedirection 找不到 https port 会每次都 warning,
            // 而且功能上由 nginx 在 80→443 层已经做掉 redirect,.NET 再做一遍是冗余。
        }

        app.UseCors();
        if (isInstalled) app.UseRateLimiter();
        app.UseSerilogRequestLogging(options =>
        {
            options.GetLevel = (ctx, elapsed, ex) =>
            {
                if (ex != null || ctx.Response.StatusCode >= 500) return Serilog.Events.LogEventLevel.Error;
                if (ctx.Response.StatusCode >= 400) return Serilog.Events.LogEventLevel.Warning;
                if (elapsed > 500) return Serilog.Events.LogEventLevel.Warning;
                return Serilog.Events.LogEventLevel.Debug;
            };
        });

        app.UseMiddleware<GlobalExceptionMiddleware>();
        app.UseMiddleware<QueryCountMiddleware>();
        app.UseStaticFiles();
        app.UseMiddleware<SetupMiddleware>();
        app.UseRouting();
        // API Key 全局身份中间件：有效 sk_ key → 设 context.User 为归属账号的 JwtAdmin 身份，
        // 使 /agent/* 和 /admin/* 接口用同一 Bearer Token 统一访问。
        // 功能包未加载时内部无副作用，故无条件挂载。
        if (isInstalled)
            app.UseMiddleware<ApiKeyMiddleware>();

        // 必须先 UseAuthentication 再 UseAuthorization：少了这一句，[Authorize] 永远拿不到
        // 已认证身份。⚠️ 只在已安装时挂：未安装模式下 JwtSetup 没跑（AddJwtAuthentication
        // 只在 isInstalled 分支里调用），此时没有任何认证处理器，
        // UseAuthentication 会抛「No authentication handlers are registered」把首请求打成 500。
        // 未安装时只有安装向导在跑，本来也不需要认证。
        if (isInstalled)
            app.UseAuthentication();

        // 开发万能 Key（X-Dev-Key → 超管身份）。默认关闭：配置为空或 Production 环境时完全无效。
        // 必须放在 UseAuthentication 之后：认证中间件在成功认证时会重写 context.User，
        // 放在它之前注入的身份会被覆盖掉（表现为「Key 对了照样 401」）。
        app.UseMiddleware<DevAccessKeyMiddleware>();
        if (DevAccessKeyMiddleware.IsEnabled(app.Environment))
        {
            Log.Logger.Warning("开发万能 Key 已启用（X-Dev-Key），严禁用于生产环境！");
        }
        // 强制认证守卫（401 的硬保证）。必须晚于 UseAuthentication/UseRouting，
        // 早于 UseAuthorization；见 RequireAuthenticationMiddleware 的说明。
        app.UseMiddleware<RequireAuthenticationMiddleware>();
        app.UseAuthorization();

        app.UseSwaggerDoc();

        // ★[F-5] feature 自定义中间件：固定锚点 = UseAuthorization 之后、MapControllers 之前
        var modules = FeatureModuleActivator.GetSorted();   // 复用 AddSbFramework 阶段排好的实例
        if (modules.Count > 0)
        {
            var featureCtx = FeatureModuleActivator.BuildAppContext(
                app.Configuration, app.Environment, isInstalled, modules,
                new SerilogLoggerFactory(Log.Logger).CreateLogger("Features"));
            foreach (var m in modules)
                m.Configure(app, featureCtx);
        }

        if (isInstalled) app.MapHealthChecks("/health");

        // 第二层授权保险：给所有控制器端点打上「需认证」元数据。
        // 第一层是 RequireAuthenticationMiddleware（对 /admin、/api 前缀硬判 401）。
        // ⚠️ 只在已安装时挂：未安装模式下 JwtSetup 没跑、没有任何认证处理器，
        // 授权中间件一旦要认证就抛「No authentication handlers are registered」，首请求直接 500。
        if (isInstalled)
            app.MapControllers().RequireAuthorization(SbFrameworkExtensions.AnyJwtPolicy);
        else
            app.MapControllers();   // 未安装：只有安装向导，无需认证元数据
        app.MapControllerRoute(
            name: "default",
            pattern: "{controller=Home}/{action=DownloadApp}/{id?}");
        app.MapRazorPages();

        // 冒烟模式跳过 DB 迁移:预检只验证"新包能启动",绝不在临时实例里改生产 schema。
        // 真实迁移仍在 flip 后的正式启动时跑。见 docs/AI_Deploy_Resilience.md 的"数据库迁移红线"。
        if (isInstalled && !smoke) app.SeedDatabase();

        if (smoke)
            Log.Logger.Warning("[SmokeTest] 冒烟模式启动:已跳过 DB 迁移与后台任务,仅供 /health 探活。");

        // ★[F-7] 启动日志：打印已加载 / 被禁用 feature 清单（含原因）
        FeatureRuntime.Catalog?.LogStartupSummary();

        return app;
    }

    /// <summary>
    /// [F-3 辅助] 把 Features:{Name} 配置节绑定到 feature 声明的强类型 Options。
    /// 标准库的 OptionsConfigurationServiceCollectionExtensions.Configure 只有泛型版，
    /// OptionsType 是运行时 Type，故反射调用 Configure&lt;TOptions&gt;(IServiceCollection, IConfiguration)。
    /// </summary>
    private static void BindFeatureOptions(IServiceCollection services, Type optionsType, IConfiguration section)
    {
        var method = typeof(Microsoft.Extensions.DependencyInjection.OptionsConfigurationServiceCollectionExtensions)
            .GetMethods()
            .First(m => m.Name == "Configure"
                        && m.IsGenericMethodDefinition
                        && m.GetParameters().Length == 2
                        && m.GetParameters()[1].ParameterType == typeof(IConfiguration));
        method.MakeGenericMethod(optionsType).Invoke(null, new object[] { services, section });
    }

    /// <summary>
    /// 启动前归档旧日志（与 Serilog 相对路径写入位置一致，用 CurrentDirectory）
    /// </summary>
    private static void ArchiveOldLogs()
    {
        var logsDir = Path.Combine(Directory.GetCurrentDirectory(), "logs");
        if (!Directory.Exists(logsDir)) return;

        var logFiles = Directory.GetFiles(logsDir, "*.*", SearchOption.TopDirectoryOnly);
        if (logFiles.Length == 0) return;

        var archiveDir = Path.Combine(logsDir, AppTime.NowInProjectZone.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(archiveDir);

        foreach (var file in logFiles)
        {
            var fileName = Path.GetFileName(file);
            File.Move(file, Path.Combine(archiveDir, fileName));
        }
    }
}
