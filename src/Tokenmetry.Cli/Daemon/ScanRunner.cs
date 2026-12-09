namespace Tokenmetry.Cli.Daemon;

using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Services;
using Tokenmetry.Infrastructure.Cache;
using Tokenmetry.Infrastructure.Configuration;
using Tokenmetry.Infrastructure.LocalIngestion;

/// <summary>一轮采集的结果（CLI 输出 / daemon 状态快照共用）。</summary>
public sealed record ScanOutcome(
    DateTimeOffset StartedAtUtc,
    TimeSpan Duration,
    int DailySummaries,
    long UsageFactRows,
    long SessionFactRows);

/// <summary>
/// 采集执行器（设计 §6.1/§6.2）：daemon 持有<b>一份</b>长期存活的管道（适配器增量状态、
/// models.dev TTL 与本地扫描缓存都因此有效），每轮只调用 <see cref="RunAsync"/>；
/// 一次性 <c>tkm scan</c> 用 <see cref="RunOnceAsync"/> 自建并释放管道。
/// </summary>
public sealed class ScanRunner(IUsageStore store, LocalIngestionDataSource pipeline)
{
    public async Task<ScanOutcome> RunAsync(CancellationToken ct)
    {
        var started = DateTimeOffset.UtcNow;
        var summaries = await pipeline.GetDailyUsageAsync(ct);
        return new ScanOutcome(
            started,
            DateTimeOffset.UtcNow - started,
            summaries.Count,
            (await store.GetUsageFactsAsync(ct)).Count,
            (await store.GetSessionFactsAsync(ct)).Count);
    }

    public static async Task<ScanOutcome> RunOnceAsync(
        AppPaths paths, AppSettings settings, CancellationToken ct)
    {
        Directory.CreateDirectory(paths.AppDataDirectory);

        var store = new SqliteUsageStore(paths.CacheDbPath);
        await store.InitializeAsync(ct);

        var registry = new IngestionScanRegistry();
        using var fileLogger = new IngestionFileLogger(paths.LogDirectory, settings.FileLoggingEnabled);
        var pipeline = LocalIngestionPipelineFactory.Create(settings, store, registry, fileLogger);
        return await new ScanRunner(store, pipeline).RunAsync(ct);
    }

    /// <summary>daemon 启动时装配一次：同一份注册表 / 文件日志 / 管道跨轮复用。</summary>
    public static LocalIngestionDataSource CreatePipeline(
        AppSettings settings,
        IUsageStore store,
        IngestionScanRegistry registry,
        IngestionFileLogger fileLogger) =>
        LocalIngestionPipelineFactory.Create(settings, store, registry, fileLogger);
}
