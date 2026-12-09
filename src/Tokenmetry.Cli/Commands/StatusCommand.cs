using Tokenmetry.Infrastructure.Cache;
using Tokenmetry.Infrastructure.Configuration;

namespace Tokenmetry.Cli.Commands;

/// <summary>
/// <c>tkm status</c> 的无 daemon 版本（Task 13 接控制 socket）：锁空闲时如实报告 not running，
/// 并从库读设备与同步游标；库不存在给下一步指引，不算错误。
/// </summary>
public static class StatusCommand
{
    public static async Task<int> RunAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        args.EnsureOnly();
        var paths = env.ResolvePaths(args.Get("data-dir"));
        stdout.WriteLine("daemon: not running");

        if (!File.Exists(paths.CacheDbPath))
        {
            stdout.WriteLine("database: not initialized — run 'tkm scan'.");
            return 0;
        }

        var store = new SqliteUsageStore(paths.CacheDbPath);
        await store.InitializeAsync(ct);
        var (lastPushedAt, lastPullSeq) = await store.GetSyncCursorAsync(ct);
        stdout.WriteLine($"data directory: {paths.AppDataDirectory}");
        stdout.WriteLine($"device id: {await store.GetLocalDeviceIdAsync(ct)}");
        stdout.WriteLine($"device name: {await store.GetLocalDeviceNameAsync(ct)}");
        stdout.WriteLine($"last pushed at: {lastPushedAt?.ToString("O") ?? "(never)"}");
        stdout.WriteLine($"last pull seq: {lastPullSeq}");
        return 0;
    }
}
