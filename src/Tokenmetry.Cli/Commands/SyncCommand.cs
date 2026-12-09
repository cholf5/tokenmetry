namespace Tokenmetry.Cli.Commands;

using System.Text.Json;
using Tokenmetry.Cli.Daemon;
using Tokenmetry.Cli.Output;
using Tokenmetry.Infrastructure.Cache;
using Tokenmetry.Infrastructure.Sync;

/// <summary>
/// <c>tkm sync</c>（设计 §7.1）：daemon 在跑时下发；否则拿锁一次性执行，push 前确保设备已注册。
/// <c>--reset-cursor</c> 先复位游标（换中继/换账号后的手工修复入口）。
/// </summary>
public static class SyncCommand
{
    public static async Task<int> RunAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        args.EnsureOnly("reset-cursor");
        var paths = env.ResolvePaths(args.Get("data-dir"));
        var settings = await SettingsFile.LoadAsync(paths, ct);

        if (!settings.SyncEnabled
            || string.IsNullOrWhiteSpace(settings.SyncEndpoint)
            || string.IsNullOrWhiteSpace(settings.SyncToken))
        {
            stderr.WriteLine("tkm: sync is not configured. Run 'tkm setup' first.");
            return 1;
        }

        if (args.GetFlag("reset-cursor"))
        {
            var store = new SqliteUsageStore(paths.CacheDbPath);
            await store.InitializeAsync(ct);
            await store.SetSyncCursorAsync(null, null, ct);
        }

        var attempt = await ControlCommands.TrySendAsync(paths, "sync", TimeSpan.FromMinutes(30), ct);
        if (attempt.TimedOut)
        {
            stderr.WriteLine(ControlCommands.TimeoutMessage);
            return 1;
        }

        var response = attempt.Response;
        if (response is not null)
        {
            if (!response.Ok)
            {
                stderr.WriteLine($"tkm: {response.Error}");
                return 1;
            }

            if (!WritePayload(stdout, args, response.PayloadJson, stderr))
            {
                return 1;
            }

            return 0;
        }

        if (InstanceLock.IsHeld(paths))
        {
            stderr.WriteLine("tkm: daemon is running but the control socket is unavailable.");
            return 1;
        }

        using var instanceLock = InstanceLock.TryAcquire(paths);
        if (instanceLock is null)
        {
            stderr.WriteLine("tkm: daemon is already running for this data directory.");
            return 1;
        }

        var localStore = new SqliteUsageStore(paths.CacheDbPath);
        await localStore.InitializeAsync(ct);
        var deviceId = await localStore.GetLocalDeviceIdAsync(ct);
        var worker = new DaemonSyncWorker(
            localStore,
            () => settings,
            () => new RelaySyncBackend(
                new HttpClient { Timeout = TimeSpan.FromSeconds(30) },
                settings.SyncEndpoint,
                settings.SyncToken,
                deviceId),
            (backend, token) => DeviceRegistration.EnsureAsync(backend, localStore, token),
            () => DateTimeOffset.UtcNow);

        try
        {
            var result = await worker.RunOnceAsync(ct);
            if (result is null)
            {
                stderr.WriteLine("tkm: sync is not configured. Run 'tkm setup' first.");
                return 1;
            }

            if (args.GetFlag("json"))
            {
                stdout.WriteLine(JsonSerializer.Serialize(result, CliJsonContext.Default.SyncRunResult));
            }
            else
            {
                WriteResult(stdout, result);
            }

            return 0;
        }
        catch (Exception ex)
        {
            stderr.WriteLine($"tkm: sync failed: {ex.Message}");
            return 1;
        }
    }

    private static bool WritePayload(TextWriter stdout, CliArguments args, string? payload, TextWriter stderr)
    {
        if (args.GetFlag("json"))
        {
            stdout.WriteLine(payload ?? "null");
        }

        if (payload is null)
        {
            if (!args.GetFlag("json"))
            {
                stderr.WriteLine("tkm: daemon reports sync is not configured (or skipped).");
            }

            return false;
        }

        var result = JsonSerializer.Deserialize(payload, CliJsonContext.Default.SyncRunResult);
        if (result is null)
        {
            if (!args.GetFlag("json"))
            {
                stderr.WriteLine("tkm: daemon reports sync is not configured (or skipped).");
            }

            return false;
        }

        if (!args.GetFlag("json"))
        {
            WriteResult(stdout, result);
        }

        return true;
    }

    private static void WriteResult(TextWriter stdout, SyncRunResult result) =>
        stdout.WriteLine(
            $"sync complete: pushed {result.PushedUsage} usage / {result.PushedSessions} sessions, "
            + $"pulled {result.PulledUsage} usage / {result.PulledSessions} sessions");
}
