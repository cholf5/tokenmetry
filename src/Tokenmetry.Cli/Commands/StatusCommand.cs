namespace Tokenmetry.Cli.Commands;

using System.Text.Json;
using Tokenmetry.Cli.Daemon;
using Tokenmetry.Cli.Output;
using Tokenmetry.Infrastructure.Cache;
using Tokenmetry.Infrastructure.Configuration;

/// <summary>
/// <c>tkm status</c>（设计 §7.1）：daemon 在跑时经控制 socket 取快照；不在时报告 not running 并读库。
/// 锁被占但 socket 不通 = 异常状态，退出 1，不谎称可降级。
/// </summary>
public static class StatusCommand
{
    public static async Task<int> RunAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        args.EnsureOnly();
        var paths = env.ResolvePaths(args.Get("data-dir"));

        var attempt = await ControlCommands.TrySendAsync(paths, "status", TimeSpan.FromSeconds(2), ct);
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

            if (args.GetFlag("json"))
            {
                stdout.WriteLine(response.PayloadJson ?? "null");
                return 0;
            }

            if (response.PayloadJson is { } payload)
            {
                var snapshot = JsonSerializer.Deserialize(payload, CliJsonContext.Default.DaemonStatusSnapshot);
                if (snapshot is not null)
                {
                    WriteSnapshot(stdout, snapshot);
                }
            }

            return 0;
        }

        if (InstanceLock.IsHeld(paths))
        {
            stderr.WriteLine("tkm: daemon is running but the control socket is unavailable.");
            return 1;
        }

        var databaseInitialized = File.Exists(paths.CacheDbPath);
        if (!databaseInitialized)
        {
            if (args.GetFlag("json"))
            {
                stdout.WriteLine(JsonSerializer.Serialize(
                    new OfflineStatusDto("not running", paths.AppDataDirectory, false, null, null, null, 0),
                    CliJsonContext.Default.OfflineStatusDto));
            }
            else
            {
                stdout.WriteLine("daemon: not running");
                stdout.WriteLine("database: not initialized — run 'tkm scan'.");
            }

            return 0;
        }

        var store = new SqliteUsageStore(paths.CacheDbPath);
        await store.InitializeAsync(ct);
        var (lastPushedAt, lastPullSeq) = await store.GetSyncCursorAsync(ct);
        var deviceId = await store.GetLocalDeviceIdAsync(ct);
        var deviceName = await store.GetLocalDeviceNameAsync(ct);

        if (args.GetFlag("json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(
                new OfflineStatusDto(
                    "not running", paths.AppDataDirectory, true, deviceId, deviceName, lastPushedAt, lastPullSeq),
                CliJsonContext.Default.OfflineStatusDto));
            return 0;
        }

        stdout.WriteLine("daemon: not running");
        stdout.WriteLine($"data directory: {paths.AppDataDirectory}");
        stdout.WriteLine($"device id: {deviceId}");
        stdout.WriteLine($"device name: {deviceName}");
        stdout.WriteLine($"last pushed at: {lastPushedAt?.ToString("O") ?? "(never)"}");
        stdout.WriteLine($"last pull seq: {lastPullSeq}");
        return 0;
    }

    private static void WriteSnapshot(TextWriter stdout, DaemonStatusSnapshot snapshot)
    {
        stdout.WriteLine($"daemon: running (pid {snapshot.Pid}, version {snapshot.Version})");
        stdout.WriteLine($"data directory: {snapshot.DataDirectory}");
        stdout.WriteLine($"device id: {snapshot.DeviceId}");
        stdout.WriteLine($"device name: {snapshot.DeviceName}");
        stdout.WriteLine($"last scan: {snapshot.LastScanAtUtc?.ToString("O") ?? "(never)"}"
            + (snapshot.LastScanMs is { } ms ? $" ({ms:F0} ms)" : string.Empty)
            + (snapshot.LastScanSummaries is { } summaries ? $", {summaries} summaries" : string.Empty));
        stdout.WriteLine($"rows: {snapshot.UsageFactRows} usage, {snapshot.SessionFactRows} sessions");
        stdout.WriteLine($"last sync: {snapshot.LastSyncAtUtc?.ToString("O") ?? "(never)"}"
            + (snapshot.LastSyncSummary is { } summary ? $" — {summary}" : string.Empty));
        if (snapshot.LastSyncError is { } error)
        {
            stdout.WriteLine($"sync error: {error}");
        }

        stdout.WriteLine($"relay version: {snapshot.RelayVersion ?? "(unknown)"}");
        stdout.WriteLine($"last pushed at: {snapshot.LastPushedAt?.ToString("O") ?? "(never)"}");
        stdout.WriteLine($"last pull seq: {snapshot.LastPullSeq}");
        if (snapshot.SnapshotRejected)
        {
            stdout.WriteLine("snapshot: rejected by relay (upgrade the relay to resume the full snapshot)");
        }
    }
}
