using System.Text.Json;
using Tokenmetry.Cli.Output;
using Tokenmetry.Infrastructure.Cache;
using Tokenmetry.Infrastructure.Configuration;

namespace Tokenmetry.Cli.Commands;

/// <summary>环境自检（设计 §7.1）：路径、库、设备、同步配置与中继可达性；绝不输出会话内容。</summary>
public static class DoctorCommand
{
    public static async Task<int> RunAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        args.EnsureOnly();
        var paths = env.ResolvePaths(args.Get("data-dir"));
        var settings = await SettingsFile.LoadAsync(paths, ct);
        var databasePresent = File.Exists(paths.CacheDbPath);

        string? deviceId = null;
        string? deviceName = null;
        if (databasePresent)
        {
            var store = new SqliteUsageStore(paths.CacheDbPath);
            await store.InitializeAsync(ct);
            deviceId = await store.GetLocalDeviceIdAsync(ct);
            deviceName = await store.GetLocalDeviceNameAsync(ct);
        }

        var tokenSet = !string.IsNullOrWhiteSpace(settings.SyncToken);
        var configured = settings.SyncEnabled
            && !string.IsNullOrWhiteSpace(settings.SyncEndpoint)
            && tokenSet;

        string? relayHealth = null;
        if (!string.IsNullOrWhiteSpace(settings.SyncEndpoint))
        {
            relayHealth = await CheckRelayAsync(settings.SyncEndpoint, ct);
        }

        if (args.GetFlag("json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(
                new DoctorReportDto(
                    paths.AppDataDirectory,
                    paths.SettingsFilePath,
                    paths.CacheDbPath,
                    databasePresent,
                    deviceId,
                    deviceName,
                    settings.SyncEnabled,
                    string.IsNullOrWhiteSpace(settings.SyncEndpoint) ? null : settings.SyncEndpoint,
                    tokenSet,
                    configured,
                    relayHealth),
                CliJsonContext.Default.DoctorReportDto));
            return 0;
        }

        stdout.WriteLine($"data directory: {paths.AppDataDirectory}");
        stdout.WriteLine($"settings file: {paths.SettingsFilePath}");
        stdout.WriteLine($"database: {paths.CacheDbPath} ({(databasePresent ? "present" : "missing")})");
        stdout.WriteLine($"log directory: {paths.LogDirectory}");
        stdout.WriteLine(deviceId is null
            ? "device: (not initialized — run 'tkm scan' or 'tkm setup')"
            : $"device id: {deviceId}");
        if (deviceName is not null)
        {
            stdout.WriteLine($"device name: {deviceName}");
        }

        stdout.WriteLine($"sync enabled: {settings.SyncEnabled}");
        stdout.WriteLine($"sync endpoint: {(string.IsNullOrWhiteSpace(settings.SyncEndpoint) ? "(not configured)" : settings.SyncEndpoint)}");
        stdout.WriteLine($"sync token: {(tokenSet ? "set" : "(not set)")}");
        stdout.WriteLine($"sync configured: {configured}");
        if (relayHealth is not null)
        {
            stdout.WriteLine($"relay health: {relayHealth}");
        }

        return 0;
    }

    private static async Task<string> CheckRelayAsync(string endpoint, CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var url = $"{endpoint.TrimEnd('/')}/health";
            using var response = await http.GetAsync(url, ct);
            return response.IsSuccessStatusCode ? "ok" : $"HTTP {(int)response.StatusCode}";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return $"unreachable ({ex.GetType().Name})";
        }
    }
}
