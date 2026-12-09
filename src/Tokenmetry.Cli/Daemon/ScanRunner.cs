namespace Tokenmetry.Cli.Daemon;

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
/// 一次性采集（设计 §6.2/§7.1）：与 daemon 用同一条 <see cref="LocalIngestionPipelineFactory"/> 管道；
/// 调用方负责实例锁与 daemon 路由，本方法只管"跑一轮并回读行数"。
/// </summary>
public static class ScanRunner
{
    public static async Task<ScanOutcome> RunAsync(
        AppPaths paths, AppSettings settings, CancellationToken ct)
    {
        var started = DateTimeOffset.UtcNow;
        Directory.CreateDirectory(paths.AppDataDirectory);

        var store = new SqliteUsageStore(paths.CacheDbPath);
        await store.InitializeAsync(ct);

        var registry = new IngestionScanRegistry();
        using var fileLogger = new IngestionFileLogger(paths.LogDirectory, settings.FileLoggingEnabled);
        var pipeline = LocalIngestionPipelineFactory.Create(settings, store, registry, fileLogger);
        var summaries = await pipeline.GetDailyUsageAsync(ct);

        return new ScanOutcome(
            started,
            DateTimeOffset.UtcNow - started,
            summaries.Count,
            (await store.GetUsageFactsAsync(ct)).Count,
            (await store.GetSessionFactsAsync(ct)).Count);
    }
}
