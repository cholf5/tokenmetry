namespace Tokenmetry.Cli.Tests.Cli;

using Tokenmetry.Infrastructure.Cache;

public sealed class ScanCommandTests
{
    [Fact]
    public async Task Scan_CreatesDatabaseAndKeepsDeviceIdStable()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // 依赖 HOME 隔离；CI 在 Linux 跑
        }

        var (app, paths, stdout, _) = TestApp.Create();
        var home = Path.Combine(paths.AppDataDirectory, "home");
        Directory.CreateDirectory(home);
        var oldHome = Environment.GetEnvironmentVariable("HOME");
        Environment.SetEnvironmentVariable("HOME", home);
        try
        {
            Assert.Equal(0, await app.RunAsync(["scan"], CancellationToken.None));

            var store = new SqliteUsageStore(paths.CacheDbPath);
            await store.InitializeAsync();
            var first = await store.GetLocalDeviceIdAsync();

            Assert.Equal(0, await app.RunAsync(["scan"], CancellationToken.None));

            Assert.Equal(first, await store.GetLocalDeviceIdAsync());
            Assert.Empty(await store.GetUsageFactsAsync());
            Assert.Contains("scan", stdout.ToString(), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", oldHome);
        }
    }
}
