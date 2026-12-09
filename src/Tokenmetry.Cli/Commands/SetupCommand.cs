using Tokenmetry.Core.Models;
using Tokenmetry.Infrastructure.Cache;
using Tokenmetry.Infrastructure.Configuration;

namespace Tokenmetry.Cli.Commands;

/// <summary>
/// <c>tkm setup</c>（设计 §7.1）：写共享 settings（SyncEnabled=true + endpoint/token）、设备名，
/// 并复位同步游标（换中继/换账号必须整份快照重推）。daemon 在跑时的热重载由 Task 13 接线。
/// </summary>
public static class SetupCommand
{
    public static async Task<int> RunAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        args.EnsureOnly("endpoint", "token", "name", "interval");
        var endpoint = args.GetRequired("endpoint");
        var token = args.GetRequired("token");
        var interval = args.GetInt("interval", defaultValue: 0);
        if (args.Has("interval") && interval < 1)
        {
            throw new CliUsageException("--interval must be an integer >= 1.");
        }

        var paths = env.ResolvePaths(args.Get("data-dir"));
        Directory.CreateDirectory(paths.AppDataDirectory);

        var settingsStore = new JsonAppSettingsStore(paths);
        var settings = await settingsStore.LoadAsync(ct);
        settings.SyncEnabled = true;
        settings.SyncEndpoint = endpoint.Trim();
        settings.SyncToken = token.Trim();
        if (interval > 0)
        {
            settings.RefreshMinutes = interval;
        }

        await SettingsFile.SaveAsync(paths, settings, ct);

        var store = new SqliteUsageStore(paths.CacheDbPath);
        await store.InitializeAsync(ct);
        await store.SetSyncCursorAsync(null, null, ct);

        var name = args.Get("name");
        if (!string.IsNullOrWhiteSpace(name))
        {
            await store.SetLocalDeviceNameAsync(name.Trim(), ct);
        }

        var deviceName = await store.GetLocalDeviceNameAsync(ct);
        await ControlNotifier.TryReloadAsync(paths, ct);
        stdout.WriteLine($"Relay configured: {settings.SyncEndpoint}");
        stdout.WriteLine($"Device: {deviceName}");
        stdout.WriteLine("Next: 'tkm sync' to push now, or 'tkm install' to run as a systemd user service.");
        return 0;
    }
}
