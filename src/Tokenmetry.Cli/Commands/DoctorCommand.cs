namespace Tokenmetry.Cli.Commands;

using Tokenmetry.Infrastructure.Cache;
using Tokenmetry.Infrastructure.Configuration;

/// <summary>环境自检（设计 §7.1）：路径、库、设备、同步配置与中继可达性；绝不输出会话内容。</summary>
public static class DoctorCommand
{
    public static async Task<int> RunAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        args.EnsureOnly();
        var paths = env.ResolvePaths(args.Get("data-dir"));
        var settings = await SettingsFile.LoadAsync(paths, ct);

        stdout.WriteLine($"data directory: {paths.AppDataDirectory}");
        stdout.WriteLine($"settings file: {paths.SettingsFilePath}");
        stdout.WriteLine($"database: {paths.CacheDbPath} ({(File.Exists(paths.CacheDbPath) ? "present" : "missing")})");
        stdout.WriteLine($"log directory: {paths.LogDirectory}");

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

        stdout.WriteLine($"sync enabled: {settings.SyncEnabled}");
        stdout.WriteLine($"sync endpoint: {(string.IsNullOrWhiteSpace(settings.SyncEndpoint) ? "(not configured)" : settings.SyncEndpoint)}");
        stdout.WriteLine($"sync token: {(string.IsNullOrWhiteSpace(settings.SyncToken) ? "(not set)" : "set")}");
        stdout.WriteLine($"sync configured: {settings.SyncEnabled && !string.IsNullOrWhiteSpace(settings.SyncEndpoint) && !string.IsNullOrWhiteSpace(settings.SyncToken)}");

        if (!string.IsNullOrWhiteSpace(settings.SyncEndpoint))
        {
            await CheckRelayAsync(settings.SyncEndpoint, stdout, ct);
        }

        return 0;
    }

    private static async Task CheckRelayAsync(string endpoint, TextWriter stdout, CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var url = $"{endpoint.TrimEnd('/')}/health";
            using var response = await http.GetAsync(url, ct);
            stdout.WriteLine($"relay health: {(response.IsSuccessStatusCode ? "ok" : $"HTTP {(int)response.StatusCode}")}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            stdout.WriteLine($"relay health: unreachable ({ex.GetType().Name})");
        }
    }
}
