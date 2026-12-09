using Tokenmetry.Core.Models;
using Tokenmetry.Infrastructure.Cache;
using Tokenmetry.Infrastructure.Configuration;

namespace Tokenmetry.Cli.Commands;

/// <summary>
/// <c>tkm config</c>（设计 §7.1）：show/path/get/set 五个 key。改 endpoint/token 时复位同步游标，
/// 与桌面端 EnableAsync 的换桶语义一致；device.name 写设备注册表。
/// </summary>
public static class ConfigCommand
{
    private static readonly string[] Keys =
        ["sync.enabled", "sync.endpoint", "sync.token", "device.name", "refresh.minutes"];

    public static async Task<int> RunAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        args.EnsureOnly();
        var subcommand = args.Positionals.Count > 0
            ? args.Positionals[0]
            : throw new CliUsageException("Usage: tkm config show|path|get <key>|set <key> <value>");

        var paths = env.ResolvePaths(args.Get("data-dir"));
        var settingsStore = new JsonAppSettingsStore(paths);

        switch (subcommand)
        {
            case "show":
                await ShowAsync(paths, settingsStore, stdout, ct);
                return 0;
            case "path":
                stdout.WriteLine(paths.SettingsFilePath);
                return 0;
            case "get":
                if (args.Positionals.Count < 2)
                {
                    throw new CliUsageException("Usage: tkm config get <key>");
                }

                await GetAsync(paths, settingsStore, args.Positionals[1], stdout, ct);
                return 0;
            case "set":
                if (args.Positionals.Count < 3)
                {
                    throw new CliUsageException("Usage: tkm config set <key> <value>");
                }

                await SetAsync(paths, settingsStore, args.Positionals[1], args.Positionals[2], ct);
                return 0;
            default:
                throw new CliUsageException($"Unknown config subcommand '{subcommand}'.");
        }
    }

    public static string MaskToken(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return "(empty)";
        }

        return token.Length >= 12 ? $"{token[..4]}…{token[^4..]}" : "***";
    }

    private static async Task ShowAsync(
        AppPaths paths, JsonAppSettingsStore settingsStore, TextWriter stdout, CancellationToken ct)
    {
        var settings = await settingsStore.LoadAsync(ct);
        stdout.WriteLine($"data directory: {paths.AppDataDirectory}");
        stdout.WriteLine($"settings file: {paths.SettingsFilePath}");
        stdout.WriteLine($"sync enabled: {settings.SyncEnabled}");
        stdout.WriteLine($"sync endpoint: {settings.SyncEndpoint}");
        stdout.WriteLine($"sync token: {MaskToken(settings.SyncToken)}");
        stdout.WriteLine($"refresh minutes: {settings.RefreshMinutes}");

        if (File.Exists(paths.CacheDbPath))
        {
            var store = new SqliteUsageStore(paths.CacheDbPath);
            await store.InitializeAsync(ct);
            stdout.WriteLine($"device id: {await store.GetLocalDeviceIdAsync(ct)}");
            stdout.WriteLine($"device name: {await store.GetLocalDeviceNameAsync(ct)}");
        }
        else
        {
            stdout.WriteLine("device: (not initialized — run 'tkm scan' or 'tkm setup')");
        }
    }

    private static async Task GetAsync(
        AppPaths paths, JsonAppSettingsStore settingsStore, string key, TextWriter stdout, CancellationToken ct)
    {
        var settings = await settingsStore.LoadAsync(ct);
        switch (key)
        {
            case "sync.enabled":
                stdout.WriteLine(settings.SyncEnabled ? "true" : "false");
                break;
            case "sync.endpoint":
                stdout.WriteLine(settings.SyncEndpoint);
                break;
            case "sync.token":
                stdout.WriteLine(MaskToken(settings.SyncToken));
                break;
            case "refresh.minutes":
                stdout.WriteLine(settings.RefreshMinutes);
                break;
            case "device.name":
                if (File.Exists(paths.CacheDbPath))
                {
                    var store = new SqliteUsageStore(paths.CacheDbPath);
                    await store.InitializeAsync(ct);
                    stdout.WriteLine(await store.GetLocalDeviceNameAsync(ct));
                }

                break;
            default:
                throw new CliUsageException($"Unknown config key '{key}'. Known: {string.Join(", ", Keys)}");
        }
    }

    private static async Task SetAsync(
        AppPaths paths, JsonAppSettingsStore settingsStore, string key, string value, CancellationToken ct)
    {
        Directory.CreateDirectory(paths.AppDataDirectory);
        var settings = await settingsStore.LoadAsync(ct);
        var resetCursor = false;

        switch (key)
        {
            case "sync.enabled":
                settings.SyncEnabled = ParseBool(key, value);
                break;
            case "sync.endpoint":
                settings.SyncEndpoint = value.Trim();
                resetCursor = true;
                break;
            case "sync.token":
                settings.SyncToken = value.Trim();
                resetCursor = true;
                break;
            case "refresh.minutes":
                if (!int.TryParse(value, out var minutes) || minutes < 1)
                {
                    throw new CliUsageException("refresh.minutes must be an integer >= 1.");
                }

                settings.RefreshMinutes = minutes;
                break;
            case "device.name":
                var name = value.Trim();
                if (name.Length == 0)
                {
                    throw new CliUsageException("device.name must not be empty.");
                }

                var store = new SqliteUsageStore(paths.CacheDbPath);
                await store.InitializeAsync(ct);
                await store.SetLocalDeviceNameAsync(name, ct);
                break;
            default:
                throw new CliUsageException($"Unknown config key '{key}'. Known: {string.Join(", ", Keys)}");
        }

        await SettingsFile.SaveAsync(paths, settings, ct);

        if (resetCursor)
        {
            var store = new SqliteUsageStore(paths.CacheDbPath);
            await store.InitializeAsync(ct);
            await store.SetSyncCursorAsync(null, null, ct);
        }

        // 游标复位之后再通知：否则 daemon 可能在复位前抢跑一轮，把新游标又推回去。
        await ControlNotifier.TryReloadAsync(paths, ct);
    }

    private static bool ParseBool(string key, string value) =>
        bool.TryParse(value, out var parsed)
            ? parsed
            : throw new CliUsageException($"{key} must be 'true' or 'false'.");
}
