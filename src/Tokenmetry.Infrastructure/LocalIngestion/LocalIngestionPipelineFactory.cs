using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Services;
using Tokenmetry.Infrastructure.Amp;
using Tokenmetry.Infrastructure.Antigravity;
using Tokenmetry.Infrastructure.ClaudeCodeJsonl;
using Tokenmetry.Infrastructure.Cindy;
using Tokenmetry.Infrastructure.Codebuff;
using Tokenmetry.Infrastructure.CodexJsonl;
using Tokenmetry.Infrastructure.CopilotSession;
using Tokenmetry.Infrastructure.Droid;
using Tokenmetry.Infrastructure.DshSession;
using Tokenmetry.Infrastructure.GeminiCli;
using Tokenmetry.Infrastructure.Grok;
using Tokenmetry.Infrastructure.GooseSqlite;
using Tokenmetry.Infrastructure.HermesSqlite;
using Tokenmetry.Infrastructure.KiloSqlite;
using Tokenmetry.Infrastructure.KimiCode;
using Tokenmetry.Infrastructure.ModelsDev;
using Tokenmetry.Infrastructure.OpenClaw;
using Tokenmetry.Infrastructure.OpenCodeSqlite;
using Tokenmetry.Infrastructure.PiAgent;
using Tokenmetry.Infrastructure.Plugins;
using Tokenmetry.Infrastructure.QwenCode;
using Tokenmetry.Infrastructure.ZCodeSqlite;

namespace Tokenmetry.Infrastructure.LocalIngestion;

/// <summary>
/// 20 源采集管道的单一装配出处（无头 CLI 设计 §4.3）：桌面 DI、SmokeScan、tkm 都从这里取同一条管道，
/// 避免调用方各自手抄适配器清单后参数漂移。设置只影响计价目录（用户覆盖 / 别名），其余行为与桌面端一致；
/// 插件源由调用方传入（CLI v1 传 null）。
/// </summary>
public static class LocalIngestionPipelineFactory
{
    public static LocalIngestionDataSource Create(
        AppSettings settings,
        IUsageStore store,
        IngestionScanRegistry? scanRegistry = null,
        IngestionFileLogger? fileLogger = null,
        IPluginSourceProvider? pluginSources = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(store);

        var pricingClient = new ModelsDevPricingClient();
        var pricingEngine = new PricingEngine(catalog: new ModelCatalog(
            pricingClient,
            ModelCatalog.MergeUserDefinitions(settings),
            settings.ModelAliases));
        var registry = scanRegistry ?? new IngestionScanRegistry();

        var cindyLocator = new CindyLogLocator();
        var cindyOwnership = new CindyOwnershipIndex(cindyLocator);
        var claude = new ClaudeCodeJsonlAdapter(scanRegistry: registry);
        var codex = new CodexJsonlAdapter(
            scanRegistry: registry,
            additionalHomeCandidates: () => cindyLocator.ResolveCodexHomes(null));
        var dsh = new DshSessionAdapter(scanRegistry: registry);
        var qwen = new QwenCodeAdapter(scanRegistry: registry);
        var kimi = new KimiCodeAdapter(scanRegistry: registry);
        var grok = new GrokAdapter(scanRegistry: registry);
        var openClaw = new OpenClawAdapter(scanRegistry: registry);
        var pi = new PiAgentAdapter(pricingEngine: pricingEngine);
        var cindy = new CindyPiAdapter(locator: cindyLocator, pricingEngine: pricingEngine);

        return new LocalIngestionDataSource(
            claude,
            codex,
            new ZCodeSqliteAdapter(),
            dsh,
            new CopilotSessionAdapter(),
            new OpenCodeSqliteAdapter(),
            new GooseSqliteAdapter(),
            new HermesSqliteAdapter(),
            new KiloSqliteAdapter(),
            new GeminiCliAdapter(),
            new AmpAdapter(),
            new DroidAdapter(),
            qwen,
            kimi,
            new CodebuffAdapter(),
            pi,
            cindy,
            grok,
            openClaw,
            new AntigravityAdapter(),
            pricingEngine,
            store,
            pricingClient,
            timeZone: null,
            registry,
            fileLogger,
            pluginSources,
            cindyOwnership);
    }
}
