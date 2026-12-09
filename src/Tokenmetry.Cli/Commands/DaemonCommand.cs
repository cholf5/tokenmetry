namespace Tokenmetry.Cli.Commands;

using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Tokenmetry.Cli.Daemon;
using Tokenmetry.Cli.Output;
using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;
using Tokenmetry.Infrastructure.Cache;
using Tokenmetry.Infrastructure.Configuration;
using Tokenmetry.Infrastructure.Sync;

/// <summary>
/// <c>tkm daemon</c>（设计 §6.1）：实例锁 + 控制 socket + 采集/同步循环 + SIGTERM/SIGINT 收尾。
/// v1 只前台运行（systemd Type=simple 管理）。
/// </summary>
public static class DaemonCommand
{
    public static async Task<int> RunAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        args.EnsureOnly("foreground");
        var paths = env.ResolvePaths(args.Get("data-dir"));
        Directory.CreateDirectory(paths.AppDataDirectory);

        var settings = await new JsonAppSettingsStore(paths).LoadAsync(ct);
        var store = new SqliteUsageStore(paths.CacheDbPath);
        await store.InitializeAsync(ct);

        using var instanceLock = InstanceLock.TryAcquire(paths);
        if (instanceLock is null)
        {
            stderr.WriteLine("tkm: daemon is already running for this data directory.");
            return 1;
        }

        Socket listener;
        try
        {
            listener = ControlServer.Bind(SocketPath.Resolve(paths));
        }
        catch (IOException ex)
        {
            stderr.WriteLine($"tkm: {ex.Message}");
            return 1;
        }

        var deviceId = await store.GetLocalDeviceIdAsync(ct);
        var deviceName = await store.GetLocalDeviceNameAsync(ct);
        var state = new DaemonState();
        state.Update(_ => new DaemonStatusSnapshot(
            Environment.ProcessId,
            CliApplication.CurrentVersion,
            paths.AppDataDirectory,
            deviceId,
            deviceName,
            LastScanAtUtc: null,
            LastScanMs: null,
            LastScanSummaries: null,
            UsageFactRows: 0,
            SessionFactRows: 0,
            LastSyncAtUtc: null,
            LastSyncSummary: null,
            LastSyncError: null,
            LastPushedAt: null,
            LastPullSeq: 0,
            RelayVersion: null,
            SnapshotRejected: false));

        var settingsRef = new SettingsRef(settings);
        var worker = new DaemonSyncWorker(
            store,
            () => settingsRef.Current,
            () => CreateBackend(settingsRef.Current, deviceId),
            (backend, token) => DeviceRegistration.EnsureAsync(backend, store, token),
            () => DateTimeOffset.UtcNow);
        var runner = new DaemonRunner(
            paths,
            store,
            settings,
            token => ScanRunner.RunAsync(paths, settingsRef.Current, token),
            token => worker.RunOnceAsync(token),
            state,
            () => DateTimeOffset.UtcNow,
            TimeSpan.FromMinutes(Math.Max(1, settings.RefreshMinutes)),
            stdout,
            updated => settingsRef.Current = updated);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        PosixSignalRegistration? sigterm = null;
        PosixSignalRegistration? sigint = null;
        if (!OperatingSystem.IsWindows())
        {
            sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
            {
                context.Cancel = true;
                cts.Cancel();
            });
            sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, context =>
            {
                context.Cancel = true;
                cts.Cancel();
            });
        }

        stdout.WriteLine($"[daemon] started (pid {Environment.ProcessId}), data {paths.AppDataDirectory}");
        var serverTask = ControlServer.RunAsync(
            listener,
            (request, token) => HandleAsync(request, paths, runner, worker, state, settingsRef, stdout, token),
            cts.Token);

        try
        {
            await runner.RunAsync(cts.Token);
        }
        finally
        {
            cts.Cancel();
            try
            {
                await serverTask;
            }
            catch (Exception)
            {
                // 控制循环收尾失败不影响退出码。
            }

            listener.Dispose();
            sigterm?.Dispose();
            sigint?.Dispose();
        }

        return 0;
    }

    private static async Task<ControlResponse> HandleAsync(
        ControlRequest request,
        AppPaths paths,
        DaemonRunner runner,
        DaemonSyncWorker worker,
        DaemonState state,
        SettingsRef settingsRef,
        TextWriter log,
        CancellationToken ct)
    {
        switch (request.Command)
        {
            case "status":
                return Ok(state.Current, CliJsonContext.Default.DaemonStatusSnapshot);
            case "scan":
                return Ok(await ScanRunner.RunAsync(paths, runner.Settings, ct), CliJsonContext.Default.ScanOutcome);
            case "sync":
                return Ok(await worker.RunOnceAsync(ct), CliJsonContext.Default.SyncRunResult);
            case "reload":
                settingsRef.Current = await new DaemonSettingsReloader(paths, log)
                    .ReloadAsync(runner.Settings, ct);
                return new ControlResponse(true, null, null);
            default:
                return new ControlResponse(false, $"Unknown command '{request.Command}'.", null);
        }
    }

    private static ControlResponse Ok<T>(T value, JsonTypeInfo<T> typeInfo) =>
        new(true, null, JsonSerializer.Serialize(value, typeInfo));

    private static ISyncBackend? CreateBackend(AppSettings settings, string deviceId)
    {
        if (string.IsNullOrWhiteSpace(settings.SyncEndpoint) || string.IsNullOrWhiteSpace(settings.SyncToken))
        {
            return null;
        }

        return new RelaySyncBackend(
            new HttpClient { Timeout = TimeSpan.FromSeconds(30) },
            settings.SyncEndpoint,
            settings.SyncToken,
            deviceId);
    }

    private sealed class SettingsRef(AppSettings initial)
    {
        public AppSettings Current { get; set; } = initial;
    }
}
