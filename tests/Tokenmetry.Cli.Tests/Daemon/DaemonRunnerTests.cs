namespace Tokenmetry.Cli.Tests.Daemon;

using Tokenmetry.Cli.Daemon;
using Tokenmetry.Core.Models;
using Tokenmetry.Infrastructure.Cache;
using Tokenmetry.Infrastructure.Configuration;
using Tokenmetry.Infrastructure.Sync;

public sealed class DaemonRunnerTests
{
    [Fact]
    public async Task Iteration_RunsScanThenSync_AndBacksOffAfterFailure()
    {
        var (_, paths, _, _) = TestApp.Create();
        var store = new SqliteUsageStore(paths.CacheDbPath);
        await store.InitializeAsync();
        var order = new List<string>();
        var attempts = 0;
        var now = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        var state = new DaemonState();
        var runner = new DaemonRunner(
            paths,
            store,
            new AppSettings { RefreshMinutes = 5 },
            _ =>
            {
                order.Add("scan");
                return Task.FromResult(new ScanOutcome(now, TimeSpan.FromSeconds(1), 0, 0, 0));
            },
            _ =>
            {
                order.Add("sync");
                attempts++;
                throw new HttpRequestException("401");
            },
            state,
            () => now,
            TimeSpan.FromMinutes(5),
            TextWriter.Null);

        await runner.RunIterationAsync(CancellationToken.None);
        Assert.Equal(["scan", "sync"], order);
        Assert.Equal(1, attempts);
        Assert.Contains("401", state.Current.LastSyncError);

        now = now.AddMinutes(1);
        await runner.RunIterationAsync(CancellationToken.None);
        Assert.Equal(1, attempts);

        now = now.AddMinutes(2);
        await runner.RunIterationAsync(CancellationToken.None);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task Iteration_KeepsLastGoodSettings_WhenFileIsCorrupt()
    {
        var (_, paths, _, _) = TestApp.Create();
        var store = new SqliteUsageStore(paths.CacheDbPath);
        await store.InitializeAsync();
        Directory.CreateDirectory(paths.AppDataDirectory);
        await File.WriteAllTextAsync(paths.SettingsFilePath, "{ not json");

        var synced = false;
        var now = DateTimeOffset.UtcNow;
        var runner = new DaemonRunner(
            paths,
            store,
            new AppSettings { SyncEnabled = true, SyncEndpoint = "http://r", SyncToken = "t" },
            _ => Task.FromResult(new ScanOutcome(now, TimeSpan.Zero, 0, 0, 0)),
            _ =>
            {
                synced = true;
                return Task.FromResult<SyncRunResult?>(null);
            },
            new DaemonState(),
            () => now,
            TimeSpan.FromMinutes(5),
            TextWriter.Null);

        await runner.RunIterationAsync(CancellationToken.None);

        Assert.True(synced);
    }

    [Fact]
    public async Task ScanNow_WaitsForRunningIteration()
    {
        var (_, paths, _, _) = TestApp.Create();
        var store = new SqliteUsageStore(paths.CacheDbPath);
        await store.InitializeAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scanCalls = 0;
        var now = DateTimeOffset.UtcNow;
        var runner = new DaemonRunner(
            paths,
            store,
            new AppSettings(),
            async _ =>
            {
                if (Interlocked.Increment(ref scanCalls) == 1)
                {
                    started.SetResult();
                    await gate.Task;
                }

                return new ScanOutcome(now, TimeSpan.Zero, 0, 0, 0);
            },
            _ => Task.FromResult<SyncRunResult?>(null),
            new DaemonState(),
            () => now,
            TimeSpan.FromMinutes(5),
            TextWriter.Null);

        var iteration = runner.RunIterationAsync(CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var scanNow = runner.RunScanNowAsync(CancellationToken.None);
        await Task.Delay(100);

        Assert.False(scanNow.IsCompleted);

        gate.SetResult();
        await iteration.WaitAsync(TimeSpan.FromSeconds(5));
        await scanNow.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, scanCalls);
    }

    [Fact]
    public async Task EndpointChange_ResetsBackoff()
    {
        var (_, paths, _, _) = TestApp.Create();
        var store = new SqliteUsageStore(paths.CacheDbPath);
        await store.InitializeAsync();
        Directory.CreateDirectory(paths.AppDataDirectory);
        var settingsStore = new JsonAppSettingsStore(paths);
        var settings = new AppSettings
        {
            SyncEnabled = true,
            SyncEndpoint = "http://old",
            SyncToken = "t",
        };
        await settingsStore.SaveAsync(settings);

        var attempts = 0;
        var now = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        var runner = new DaemonRunner(
            paths,
            store,
            settings,
            _ => Task.FromResult(new ScanOutcome(now, TimeSpan.Zero, 0, 0, 0)),
            _ =>
            {
                attempts++;
                throw new HttpRequestException("401");
            },
            new DaemonState(),
            () => now,
            TimeSpan.FromMinutes(5),
            TextWriter.Null);

        await runner.RunIterationAsync(CancellationToken.None);
        Assert.Equal(1, attempts);

        settings.SyncEndpoint = "http://new";
        await settingsStore.SaveAsync(settings);

        now = now.AddMinutes(1); // 原退避是 2 分钟；换 endpoint 后应立即重试
        await runner.RunIterationAsync(CancellationToken.None);

        Assert.Equal(2, attempts);
    }
}
