using Tokenmetry.Infrastructure.Configuration;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Services;
using Tokenmetry.Infrastructure.Antigravity;
using Tokenmetry.Infrastructure.Amp;
using Tokenmetry.Infrastructure.Cache;
using Tokenmetry.Infrastructure.ClaudeCodeJsonl;
using Tokenmetry.Infrastructure.Cindy;
using Tokenmetry.Infrastructure.Codebuff;
using Tokenmetry.Infrastructure.CodexJsonl;
using Tokenmetry.Infrastructure.CopilotSession;
using Tokenmetry.Infrastructure.DshSession;
using Tokenmetry.Infrastructure.Droid;
using Tokenmetry.Infrastructure.GeminiCli;
using Tokenmetry.Infrastructure.Grok;
using Tokenmetry.Infrastructure.GooseSqlite;
using Tokenmetry.Infrastructure.HermesSqlite;
using Tokenmetry.Infrastructure.KiloSqlite;
using Tokenmetry.Infrastructure.KimiCode;
using Tokenmetry.Infrastructure.LocalIngestion;
using Tokenmetry.Infrastructure.OpenClaw;
using Tokenmetry.Infrastructure.OpenCodeSqlite;
using Tokenmetry.Infrastructure.PiAgent;
using Tokenmetry.Infrastructure.Plugins;
using Tokenmetry.Infrastructure.QwenCode;
using Tokenmetry.Infrastructure.ZCodeSqlite;
using Tokenmetry.Infrastructure.ModelsDev;
using Tokenmetry.App.Services;
using Tokenmetry.App.Update;
using Tokenmetry.App.ViewModels;

namespace Tokenmetry.App.DependencyInjection;

public static class AppServices
{
    private static IServiceProvider? _provider;

    /// <summary>
    /// 测试宿主的 AppData 根覆盖（A-2）：headless 测试进程启动真实 App（OnFrameworkInitializationCompleted
    /// → Initialize）时，store / settings 落到测试临时目录，<b>禁止触碰真实用户数据</b>
    /// （此前无条件 CreateDefault() 使测试读写本机 LocalApplicationData 下的 ccusage.db）。
    /// 须在首次 <see cref="Initialize"/> 前设置（SemiTestAppBuilder.BuildAvaloniaApp 内）。
    /// </summary>
    public static AppPaths? PathsOverride { get; set; }

    public static void Initialize()
    {
        var services = new ServiceCollection();
        var paths = PathsOverride ?? AppPaths.CreateDefault();
        var settingsStore = new JsonAppSettingsStore(paths);
        // 启动期 sync-over-async 死锁修复（真机实测启动假死）：本方法在主线程于 Avalonia 启动
        // 序列内执行，此时 Dispatcher 尚未泵消息。直接 GetResult() 等待异步 IO 时，一旦某个
        // await 真异步完成（如 settings.json 存在时 JsonSerializer.DeserializeAsync 的续延），
        // 续延被投递到 AvaloniaSynchronizationContext（= 主线程），而主线程正阻塞在本等待上——
        // 互相等死。Task.Run 把整条异步链搬到线程池（无线程池外的同步上下文，续延就地完成），
        // GetResult 拿到的是已完成的 Task。首例触发：语言自动保存首次写出 settings.json 后，
        // 下一次启动 LoadAsync 走读取路径即卡死（settings.json 不存在时 LoadAsync 同步短路，
        // 从不触发——故此雷长期潜伏）。
        var settings = Task.Run(() => settingsStore.LoadAsync()).GetAwaiter().GetResult();

        services.AddSingleton(paths);
        services.AddSingleton<AppSettings>(settings);
        services.AddSingleton<IAppSettingsStore>(settingsStore);
        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<IToastService, ToastService>();
        // I-CALC 模型计价器（独立工具窗口，托盘/macOS Tools 菜单共用入口；不进统计信息架构）。
        services.AddSingleton<PriceCalculatorLauncher>();
        // I-039 更新（设置页 / 托盘 / 主窗横幅共享同一状态；网络只在实际检查/下载时发生）。
        // 更新日志记录「有一次更新正在生效」，重启后的新版本靠它判断成功与否并弹「已更新到 vX」；
        // 与 settings.json 同目录，不进缓存库（隐私红线只提聚合事实；这里只是版本号与备份路径）。
        services.AddSingleton(sp => new UpdateService(
            new UpdateChecker(),
            sp.GetRequiredService<AppSettings>(),
            sp.GetRequiredService<IAppSettingsStore>(),
            // 更新替换文件前停掉常驻插件宿主（Windows 上会锁住 plugin-host/）。惰性解析：
            // 宿主不可用时 GetService 返回 null，更新照常进行。
            beforeApply: () => sp.GetService<IPluginHostClient>()?.StopAll(),
            journal: new UpdateJournal(Path.Combine(
                sp.GetRequiredService<AppPaths>().AppDataDirectory, "update-state.json"))));
        // S-006 开机自启动注册（设置页开关的 OS 出口；headless 测试宿主禁止真实调用，见管理器注释）
        services.AddSingleton<IAutoStartManager, AutoStartManager>();
        // D-003 全局筛选状态（时间范围 + Agent）：单例，顶部栏写入、各页 VM 订阅
        services.AddSingleton<FilterStateService>();
        // 时间范围持久化：启动应用上次的档位/自定义起止，此后顶部栏变更即存（FilterStatePersistence）
        services.AddSingleton<FilterStatePersistence>();
        // D-020 用户自定义相对时间预设：单点装载/增删/落盘，依赖上面三个单例
        services.AddSingleton<TimeRangePresetService>();
        // 跨设备同步（relay 设计 §4.6）：开关即时生效、定时轮询 + 失败指数退避；
        // 未开启时后端不建、定时器不启（G3 零出站）。筛选面接线（强制本机/设备清单）见 FilterStateService。
        services.AddSingleton<SyncStateService>();

        // Core services
        services.AddSingleton<DateRangeService>();
        services.AddSingleton<DashboardService>();
        services.AddSingleton<AnomalyDetector>();

        // 定价引擎（I-003）：models.dev 客户端单例，后台刷新由本地采集数据源的刷新入口触发。
        // I-035 模型目录：价格 / 厂商 / 图标 / 聚合身份的唯一出处，单例共享给计价引擎与查询服务
        // （两份目录会让"设置页改的价"与"统计用的身份"分叉）。用户层来自设置：ModelDefinitions 是
        // 新字段，PricingOverrides 是旧字段（只读桥，装载时折算成目录条目，不丢老配置）——
        // 合并口径在 ModelCatalog.MergeUserDefinitions 一处，设置页热更新也必须走同一份。
        var pricingClient = new ModelsDevPricingClient();
        services.AddSingleton(pricingClient);
        services.AddSingleton<IRemotePricingSource>(pricingClient);
        services.AddSingleton(_ => new ModelCatalog(
            pricingClient,
            ModelCatalog.MergeUserDefinitions(settings),
            settings.ModelAliases));
        // 头像解析（模型目录自定义头像 → 全应用图标槽）：单例共享同一目录，身份与头像不分叉。
        services.AddSingleton<ModelAvatarResolver>();
        services.AddSingleton(sp => new PricingEngine(catalog: sp.GetRequiredService<ModelCatalog>()));

        // I-045 采集管线文件日志（默认开，设置页可关）：App 单例，随管道埋点逐轮写 app.log。
        // headless 测试宿主经 PathsOverride 落测试临时目录；开关关闭（或目录不可建）时零写盘。
        var ingestionLogger = new IngestionFileLogger(paths.LogDirectory, settings.FileLoggingEnabled);
        services.AddSingleton(ingestionLogger);

        // 本地采集适配器（I-005 接线）：单例——JSONL 适配器实例持有增量扫描状态（文件 mtime/大小记账 + 消息级
        // 去重），跨刷新只重解析变更文件；ZCode SQLite 适配器无扫描状态（账本单文件持续变化，每次全量重读）；
        // DSH 会话适配器（I-007）与 Copilot CLI 会话适配器（I-008）持有与 Claude/Codex 同一套增量记账状态
        // （变更的日志整文件重解析，差分/fold 状态只在单文件解析内存活）。
        // 并发进入由 LocalIngestionDataSource 的管道信号量串行化。
        // I-046：扫描注册表同实例注入共用引擎的适配器（Claude/Codex/DSH/Qwen/Kimi/Grok/OpenClaw），
        // 源内进度经适配器透传进注册表（其余源全量查询秒级完成，不做源内进度）。
        services.AddSingleton<IngestionScanRegistry>();
        services.AddSingleton<IIngestionScanReader>(sp => sp.GetRequiredService<IngestionScanRegistry>());

        // 自定义 Agent 插件：路径根 / 目录 / 安装器 / 宿主客户端 / 采集源提供者。
        // 三条路径由 AppPaths 派生（Infrastructure 不引用 App）；启用状态唯一来源是 plugins.json。
        var pluginPaths = new PluginPaths(
            paths.PluginsDirectory,
            paths.PluginDataDirectory,
            paths.PluginRegistryFilePath);
        services.AddSingleton(pluginPaths);
        services.AddSingleton<IPluginCatalog>(sp => new PluginCatalog(sp.GetRequiredService<PluginPaths>()));
        // Task 7：插件 Agent 图标——PNG 解码器（按路径缓存）+ 显示名 → 图标解析（未命中委托内置映射）。
        services.AddSingleton<IPluginIconLoader, AvaloniaPluginIconLoader>();
        services.AddSingleton(sp => new AgentIconService(
            sp.GetRequiredService<IPluginCatalog>(),
            sp.GetRequiredService<IPluginIconLoader>()));
        // 保留名 = 内置 Agent 名（单一出处：LocalIngestionDataSource.BuiltInAgentNames）+ 已安装插件显示名。
        services.AddSingleton<IPluginInstaller>(sp => new PluginInstaller(
            sp.GetRequiredService<IPluginCatalog>(),
            sp.GetRequiredService<PluginPaths>(),
            LocalIngestionDataSource.BuiltInAgentNames));

        // 宿主可执行文件缺失（发布包未带 / 精简安装）时插件功能不可用，但应用照常启动：
        // provider 返回空清单、不抛异常；插件服务不注册宿主客户端。
        var pluginHostPath = PluginHostLocator.Locate();
        if (pluginHostPath is not null)
        {
            // 10 分钟扫描超时：首次全量解析大日志可能很慢；与采集 gate（30 分钟）同量级但更紧，
            // 保证挂死宿主不会永久占住该插件的扫描门闩。
            services.AddSingleton<IPluginHostClient>(_ => new PluginHostClient(
                new PluginHostProcessFactory(
                    pluginHostPath,
                    pluginPaths.PluginDataDirectory,
                    line => ingestionLogger.WriteLine(line)),
                TimeSpan.FromMinutes(10)));
            services.AddSingleton<IPluginSourceProvider>(sp => new PluginSourceProvider(
                sp.GetRequiredService<IPluginCatalog>(),
                sp.GetRequiredService<IPluginHostClient>(),
                sp.GetRequiredService<IngestionScanRegistry>()));
        }
        else
        {
            services.AddSingleton<IPluginSourceProvider>(_ => UnavailablePluginSourceProvider.Instance);
        }

        // Task 8：插件管理 UI 服务——文件选择走主窗 StorageProvider，安装/卸载确认走模态窗；
        // 区块 VM 与数据与计价页同为单例。重扫经 BackgroundRefreshService 的全局单飞通道
        // （与定时器/设置页同一实例，触发合并）。宿主缺失时 hostPath = null，区块只读且安装禁用。
        services.AddSingleton<IPluginFilePicker, AvaloniaPluginFilePicker>();
        services.AddSingleton<IPluginInstallConfirmation, AvaloniaPluginInstallConfirmation>();
        services.AddSingleton(sp => new PluginsSectionViewModel(
            sp.GetRequiredService<IPluginCatalog>(),
            sp.GetRequiredService<IPluginInstaller>(),
            sp.GetRequiredService<IPluginSourceProvider>(),
            sp.GetRequiredService<IPluginFilePicker>(),
            sp.GetRequiredService<IPluginInstallConfirmation>(),
            sp.GetRequiredService<AgentIconService>(),
            sp.GetRequiredService<IngestionScanRegistry>(),
            rescan: () => sp.GetRequiredService<BackgroundRefreshService>().TriggerRefreshAsync(),
            hostPath: pluginHostPath));

        services.AddSingleton(sp => new ClaudeCodeJsonlAdapter(scanRegistry: sp.GetRequiredService<IngestionScanRegistry>()));
        services.AddSingleton<IClaudeCodeJsonlAdapter>(sp => sp.GetRequiredService<ClaudeCodeJsonlAdapter>());
        // Cindy（桌面 Agent 宿主）目录发现：区域 userData 目录可同机并存（Cindy / CindyGlobal / 历史
        // xdt-maker / CindyHost profile；dev 的 CindyDev 有意不统计），Codex runtime 的私有 home 也由它
        // 提供给 Codex 适配器。
        services.AddSingleton(_ => new CindyLogLocator());
        // 宿主归属索引：只读 Cindy owner 库，把共享目录里的 Claude/Codex 会话对回 Cindy。
        services.AddSingleton(sp => new CindyOwnershipIndex(sp.GetRequiredService<CindyLogLocator>()));
        services.AddSingleton(sp => new CodexJsonlAdapter(
            scanRegistry: sp.GetRequiredService<IngestionScanRegistry>(),
            additionalHomeCandidates: () => sp.GetRequiredService<CindyLogLocator>().ResolveCodexHomes(null)));
        services.AddSingleton<ICodexJsonlAdapter>(sp => sp.GetRequiredService<CodexJsonlAdapter>());
        services.AddSingleton<ZCodeSqliteAdapter>();
        services.AddSingleton<IZCodeSqliteAdapter>(sp => sp.GetRequiredService<ZCodeSqliteAdapter>());
        services.AddSingleton<DshSessionAdapter>(sp => new DshSessionAdapter(scanRegistry: sp.GetRequiredService<IngestionScanRegistry>()));
        services.AddSingleton<IDshSessionAdapter>(sp => sp.GetRequiredService<DshSessionAdapter>());
        services.AddSingleton<CopilotSessionAdapter>();
        services.AddSingleton<ICopilotSessionAdapter>(sp => sp.GetRequiredService<CopilotSessionAdapter>());
        services.AddSingleton<OpenCodeSqliteAdapter>();
        services.AddSingleton<IOpenCodeSqliteAdapter>(sp => sp.GetRequiredService<OpenCodeSqliteAdapter>());
        services.AddSingleton<GooseSqliteAdapter>();
        services.AddSingleton<IGooseSqliteAdapter>(sp => sp.GetRequiredService<GooseSqliteAdapter>());
        services.AddSingleton<HermesSqliteAdapter>();
        services.AddSingleton<IHermesSqliteAdapter>(sp => sp.GetRequiredService<HermesSqliteAdapter>());
        services.AddSingleton<KiloSqliteAdapter>();
        services.AddSingleton<IKiloSqliteAdapter>(sp => sp.GetRequiredService<KiloSqliteAdapter>());
        services.AddSingleton<GeminiCliAdapter>();
        services.AddSingleton<IGeminiCliAdapter>(sp => sp.GetRequiredService<GeminiCliAdapter>());
        services.AddSingleton<AmpAdapter>();
        services.AddSingleton<IAmpAdapter>(sp => sp.GetRequiredService<AmpAdapter>());
        services.AddSingleton<DroidAdapter>();
        services.AddSingleton<IDroidAdapter>(sp => sp.GetRequiredService<DroidAdapter>());
        services.AddSingleton(sp => new QwenCodeAdapter(scanRegistry: sp.GetRequiredService<IngestionScanRegistry>()));
        services.AddSingleton<IQwenCodeAdapter>(sp => sp.GetRequiredService<QwenCodeAdapter>());
        services.AddSingleton(sp => new KimiCodeAdapter(scanRegistry: sp.GetRequiredService<IngestionScanRegistry>()));
        services.AddSingleton<IKimiCodeAdapter>(sp => sp.GetRequiredService<KimiCodeAdapter>());
        services.AddSingleton<CodebuffAdapter>();
        services.AddSingleton<ICodebuffAdapter>(sp => sp.GetRequiredService<CodebuffAdapter>());
        services.AddSingleton<PiAgentAdapter>(sp => new PiAgentAdapter(
            pricingEngine: sp.GetRequiredService<PricingEngine>())); // PI-3（I-024）：identity cost 与主管道同一引擎（用户覆盖 / 远程数据同源）。
        services.AddSingleton<IPiAgentAdapter>(sp => sp.GetRequiredService<PiAgentAdapter>());
        // Cindy（桌面 Agent 宿主）Pi runtime：Agent 恒为 "Cindy"。Codex runtime 的私有 home 由上面的
        // Codex 适配器附加发现根入账（归属 = Codex 引擎）；Claude runtime 的 transcript 在共享
        // ~/.claude 下由 Claude 适配器入账。identity cost 同 Pi 接共享计价引擎。
        services.AddSingleton<CindyPiAdapter>(sp => new CindyPiAdapter(
            locator: sp.GetRequiredService<CindyLogLocator>(),
            pricingEngine: sp.GetRequiredService<PricingEngine>()));
        services.AddSingleton<ICindyAdapter>(sp => sp.GetRequiredService<CindyPiAdapter>());
        services.AddSingleton(sp => new GrokAdapter(scanRegistry: sp.GetRequiredService<IngestionScanRegistry>()));
        services.AddSingleton<IGrokAdapter>(sp => sp.GetRequiredService<GrokAdapter>());
        services.AddSingleton(sp => new OpenClawAdapter(scanRegistry: sp.GetRequiredService<IngestionScanRegistry>()));
        services.AddSingleton<IOpenClawAdapter>(sp => sp.GetRequiredService<OpenClawAdapter>());
        services.AddSingleton<AntigravityAdapter>();
        services.AddSingleton<IAntigravityAdapter>(sp => sp.GetRequiredService<AntigravityAdapter>());

        // 数据源：默认本地采集（I-005，无 ccusage CLI、断网可出数）。
        // S-002：采集扫描状态注册表（单例）随本地采集源装配——管道组合（20 个适配器）在此注册，
        // 每轮刷新逐源登记扫描快照，设置页数据源表读取（"已识别数据源"不手写清单）。
        services.AddSingleton<LocalIngestionDataSource>(sp => new LocalIngestionDataSource(
            sp.GetRequiredService<IClaudeCodeJsonlAdapter>(),
            sp.GetRequiredService<ICodexJsonlAdapter>(),
            sp.GetRequiredService<IZCodeSqliteAdapter>(),
            sp.GetRequiredService<IDshSessionAdapter>(),
            sp.GetRequiredService<ICopilotSessionAdapter>(),
            sp.GetRequiredService<IOpenCodeSqliteAdapter>(),
            sp.GetRequiredService<IGooseSqliteAdapter>(),
            sp.GetRequiredService<IHermesSqliteAdapter>(),
            sp.GetRequiredService<IKiloSqliteAdapter>(),
            sp.GetRequiredService<IGeminiCliAdapter>(),
            sp.GetRequiredService<IAmpAdapter>(),
            sp.GetRequiredService<IDroidAdapter>(),
            sp.GetRequiredService<IQwenCodeAdapter>(),
            sp.GetRequiredService<IKimiCodeAdapter>(),
            sp.GetRequiredService<ICodebuffAdapter>(),
            sp.GetRequiredService<IPiAgentAdapter>(),
            sp.GetRequiredService<ICindyAdapter>(),
            sp.GetRequiredService<IGrokAdapter>(),
            sp.GetRequiredService<IOpenClawAdapter>(),
            sp.GetRequiredService<IAntigravityAdapter>(),
            sp.GetRequiredService<PricingEngine>(),
            sp.GetRequiredService<IUsageStore>(),
            pricingClient,
            timeZone: null,
            sp.GetRequiredService<IngestionScanRegistry>(),
            sp.GetRequiredService<IngestionFileLogger>(),
            pluginSources: sp.GetRequiredService<IPluginSourceProvider>(),
            cindyOwnership: sp.GetRequiredService<CindyOwnershipIndex>()));
        services.AddSingleton<IUsageDataSource>(sp => sp.GetRequiredService<LocalIngestionDataSource>());
        // I-042：价格/别名热更新后的强制全量通道（I-037 契约在无变化短路下的新编码）
        services.AddSingleton<IAggregationInvalidator>(sp => sp.GetRequiredService<LocalIngestionDataSource>());

        // Facts 存储（I-002）：启动时执行顺序迁移（同上：经 Task.Run 隔离异步链，防启动期
        // sync-over-async 死锁——SQLite 迁移内部的 await 同样可能真异步完成）
        Directory.CreateDirectory(paths.AppDataDirectory);
        var store = new SqliteUsageStore(paths.CacheDbPath);
        Task.Run(() => store.InitializeAsync()).GetAwaiter().GetResult();
        services.AddSingleton<IUsageStore>(store);
        // 设置同步账面（settings-sync 设计 §5.1）：同一 SQLite 实例，独立接口只暴露设置同步面。
        services.AddSingleton<ISettingsSyncStateStore>(store);
        services.AddSingleton<CacheService>();

        // 模型名归一解析（I-035 起由模型目录承担）：别名映射是目录的一层，查询服务与计价引擎
        // 共享同一份目录——"设置页关联的名字"因此同时决定聚合与价格（此前只有聚合）。
        services.AddSingleton<IModelNameResolver>(sp => sp.GetRequiredService<ModelCatalog>());

        // UI 聚合查询服务（I-028/I-029）：facts 存储之上的只读聚合面（日序列 / KPI / 维度 / 会话 / 小时分布），
        // 时区用本机（与采集侧 facts 分桶默认一致）；模型维度经模型目录归一（无映射时恒等）。
        services.AddSingleton<IUsageQueryService>(sp =>
            new UsageQueryService(store, modelNameResolver: sp.GetRequiredService<ModelCatalog>()));

        // D-008 筛选选项目录（Agent/模型/项目清单）：I-029 维度查询 + 服务层缓存，
        // 全局 Agent 下拉（FilterStateService）与右栏快速筛选共用同一份（单一真相源）。
        services.AddSingleton<AgentCatalogService>();

        // ViewModels
        services.AddTransient<MainWindowViewModel>();
        // Q-002：DashboardViewModel 为后台采集刷新锚点（无视图挂载，headless VM——定案见其类型注释）；
        // 旧 ReportsViewModel / ModelBreakdownViewModel / TrendSpikeViewModel 随旧视图一并移除。
        services.AddTransient<DashboardViewModel>();
        // S-002/S-004：设置页与数据与计价页 VM 均为单例生命周期（MainWindowViewModel 持有同一实例，
        // 外壳 CreatePage 复用，主题选中态 / 数据源表跨导航保持）；数据与计价页的数据源表刷新经
        // INavigationAware.OnNavigatedTo（重进刷新，定案见 S-002 卡 Dev Log）。
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<DataPricingViewModel>(sp => new DataPricingViewModel(
            sp.GetRequiredService<AppSettings>(),
            sp.GetRequiredService<IAppSettingsStore>(),
            sp.GetRequiredService<IIngestionScanReader>(),
            sp.GetRequiredService<BackgroundRefreshService>(),
            sp.GetRequiredService<IToastService>(),
            sp.GetRequiredService<IUsageQueryService>(),
            sp.GetRequiredService<ModelCatalog>(),
            sp.GetRequiredService<IAggregationInvalidator>(),
            sp.GetRequiredService<AgentIconService>(),
            plugins: sp.GetRequiredService<PluginsSectionViewModel>()));
        // 右栏（SessionsPanelViewModel）已随 2026-10-18 右栏撤除删除：最近会话直接删、
        // 快速筛选并入顶栏全局四维（docs/plans/2026-10-18-right-rail-removal-design.md）。

        // S-002 审查修复（P0）：后台刷新服务在容器内正常注册——设置页 / 数据与计价页 VM 的嵌套
        // 构造注入与顶层 Get<T> 解析到同一实例。此前"late map（RegisterInstance 只拦截顶层 Get<T>，
        // 嵌套构造注入不经过它）+ 兜底空转实例"的设计使真机重扫命中兜底实例成假成功，两者均已删除（late map
        // 无其余调用方，兜底实例由 BackgroundRefreshWiring 的"未接线如实失败"语义取代）。
        // 刷新动作经 BackgroundRefreshWiring 执行：dashboard 与外壳 VM 在 App 启动序列就绪后 Attach；
        // headless 测试宿主不执行启动序列，其下未接线重扫得到明确的"扫描失败"而非假成功。
        var refreshWiring = new BackgroundRefreshWiring();
        services.AddSingleton(refreshWiring);
        // 间隔下限钳到 1 分钟：settings.json 手改可绕过设置页 1–1440 校验，非正数会让
        // Timer 构造（dueTime/period ≤0）抛异常崩启动；默认 5 分钟（S-007）在 AppSettings 层。
        services.AddSingleton(new BackgroundRefreshService(refreshWiring.RunRefreshAsync, Math.Max(1, settings.RefreshMinutes)));

        _provider = services.BuildServiceProvider();

        // 先重扫插件目录（只读已安装/启用状态；宿主可执行文件缺失时 provider 为空提供者）。
        // 采集源在下一步物化（内置源先登记），插件源 Refresh 放在其后，顺序说明见下。
        _provider.GetRequiredService<IPluginCatalog>()
            .ReloadAsync(System.Threading.CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        // S-002：启动即物化本地采集源（构造侧向扫描注册表登记管道组合——"已识别的数据源"清单），
        // 不依赖 DashboardViewModel 的解析时机；真正的扫描仍只在刷新时发生。
        // 顺序有意在插件源 Refresh 之前：内置源的注册序因此稳定排在插件行前面
        //（管道每轮重读 provider 快照，首轮扫描照样包含已启用插件）。
        _provider.GetRequiredService<LocalIngestionDataSource>();

        // 再刷新插件采集源提供者，登记已启用插件（注册到内置源之后）。
        _provider.GetRequiredService<IPluginSourceProvider>().Refresh();

        // 时间预设装载：先于 FilterStatePersistence.Apply——持久化的选中 Id 可指向用户预设，
        // 未装载时 "preset:<id>" 解析不到清单条目会误回落默认档。
        _provider.GetRequiredService<TimeRangePresetService>().Load();
        // 时间范围持久化接线：先于外壳 VM 解析应用上次的档位/自定义起止（各页 VM 构造时读到的
        // 已是恢复后的筛选），此后顶部栏变更即存。设置必须已加载（上方 LoadAsync）。
        _provider.GetRequiredService<FilterStatePersistence>().Apply();

        // 同步状态 → 筛选面接线（relay 设计 A12/U5）：SyncStateService.Changed（启动装载/每轮收尾/
        // 开关与设备清单变化）时，把开关与本机 id 投影进全局筛选，并按设备清单（全部 + 本机 + 远端）
        // 重建设备下拉。关闭同步时只投影状态（设备下拉由 IsSyncEnabled 控制不渲染）。
        // headless 测试宿主不走 App 启动序列 → 不接线（同 BackgroundRefreshWiring 的语义），
        // 其筛选测试直接对 FilterStateService 赋值驱动。
        var syncStateService = _provider.GetRequiredService<SyncStateService>();
        var filterState = _provider.GetRequiredService<FilterStateService>();
        syncStateService.Changed += () => _ = WireSyncStateToFiltersAsync(syncStateService, filterState, store);
        // 应用设置同步回流（settings-sync 设计 §5.3）：runner 已在后台把值写回 AppSettings，
        // 这里 marshal 到 UI 线程做热应用（主题字典/语言/预设清单）与设置页重投影。
        syncStateService.SettingsApplied += keys =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() => ApplySyncedSettings(keys));
    }

    /// <summary>设置同步拉回值的热应用（UI 线程）：先落效果（主题字典/全局语言/预设清单），再让设置页重投影。</summary>
    private static void ApplySyncedSettings(IReadOnlyList<string> keys)
    {
        try
        {
            if (_provider is null)
            {
                return;
            }

            var settings = _provider.GetRequiredService<AppSettings>();
            if (keys.Contains(SettingsSyncKeys.ThemePalette) || keys.Contains(SettingsSyncKeys.Theme))
            {
                _provider.GetRequiredService<IThemeService>().Apply(settings.ThemePalette, settings.Theme);
            }

            if (keys.Contains(SettingsSyncKeys.Language))
            {
                Localization.Translations.ApplyPreference(settings.Language);
            }

            if (keys.Contains(SettingsSyncKeys.CustomTimePresets))
            {
                _provider.GetRequiredService<TimeRangePresetService>().Load();
            }

            if (keys.Contains(SettingsSyncKeys.PriceCalculatorRatioPresets))
            {
                // 计价器窗口关窗即弃；开着时热重读，避免下一次保存用旧清单覆盖同步来的预设。
                _provider.GetRequiredService<Services.PriceCalculatorLauncher>().ReloadSyncedPresets();
            }

            _provider.GetRequiredService<SettingsViewModel>().ApplySyncedSettings(keys);
        }
        catch (Exception ex)
        {
            // 热应用失败不打断同步管线；设置值已在 AppSettings 落盘，下次启动仍按新值生效。
            Console.Error.WriteLine($"[Tokenmetry] 应用同步设置失败：{ex.Message}");
        }
    }

    /// <summary>把同步状态与设备清单注入全局筛选（Changed 回调；store 读可离线程，写入侧自行 marshal UI）。</summary>
    private static async Task WireSyncStateToFiltersAsync(SyncStateService syncState, FilterStateService filters, IUsageStore store)
    {
        try
        {
            // 轮次开始的 Changed（IsSyncing=true）只服务同步状态 UI；若开关/本机 id 未变，设备清单
            // 与筛选投影留到轮次结束的 Changed——否则每轮同步前会多一次总览全表重查，结束的
            // Changed 仍会投影（拉取到的新远端行不丢）。关闭/切换账号等状态变化不会被跳过。
            if (syncState.IsSyncing
                && filters.IsSyncEnabled == syncState.IsEnabled
                && filters.LocalDeviceId == syncState.LocalDeviceId)
            {
                return;
            }

            filters.IsSyncEnabled = syncState.IsEnabled;
            filters.LocalDeviceId = syncState.LocalDeviceId;
            if (!syncState.IsEnabled)
            {
                filters.UpdateDeviceOptions([DeviceFilterOption.All]);
                return;
            }

            var localName = await store.GetLocalDeviceNameAsync();
            var remotes = await store.GetRemoteDevicesAsync();
            var options = new List<DeviceFilterOption> { DeviceFilterOption.All, new(syncState.LocalDeviceId, localName) };
            options.AddRange(remotes.Select(device => new DeviceFilterOption(device.DeviceId, device.Name)));
            filters.UpdateDeviceOptions(options);
        }
        catch
        {
            // 接线失败不冒泡进 Changed 触发方（采集/同步管线）；下一轮 Changed 重试。
        }
    }

    /// <summary>
    /// 进程退出收尾：释放在跑的插件宿主进程。挂在既有统一退出生命周期点（<c>desktop.Exit</c>，
    /// 托盘退出 / desktop.Shutdown / 自更新重启都会触发）；宿主可执行文件缺失时客户端未注册，
    /// 此处空操作。DisposeAsync 内部逐个同步 Kill 进程树，等待完成避免退出后残留子进程。
    /// </summary>
    public static void ShutdownPluginHost()
    {
        if (_provider?.GetService<IPluginHostClient>() is not { } client)
        {
            return;
        }

        try
        {
            client.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch
        {
            // 退出路径尽力而为：单个进程清理异常不阻塞进程退出。
        }
    }

    public static T Get<T>() where T : notnull
    {
        if (_provider == null)
        {
            throw new InvalidOperationException("AppServices not initialized. Call Initialize() first.");
        }

        return _provider.GetRequiredService<T>();
    }
}
