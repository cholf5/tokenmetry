namespace Tokenmetry.Cli.Tests.Query;

using Tokenmetry.Core.Models;
using Tokenmetry.Infrastructure.Cache;

public sealed class DimensionCommandTests
{
    [Fact]
    public async Task Devices_ResolveLocalDeviceName()
    {
        var (app, paths, stdout, _) = TestApp.Create();
        var store = new SqliteUsageStore(paths.CacheDbPath);
        await store.InitializeAsync();
        var localName = await store.GetLocalDeviceNameAsync();
        await store.UpsertUsageFactsAsync(
        [
            new UsageFact
            {
                Day = "2026-12-01",
                Grain = UsageFactGrain.Full,
                Agent = "Claude Code",
                TotalTokens = 10,
                CostUsd = 0.01m,
            },
        ]);

        var code = await app.RunAsync(
            ["devices", "--from", "2026-12-01", "--to", "2026-12-01"], CancellationToken.None);

        Assert.Equal(0, code);
        var text = stdout.ToString();
        Assert.Contains(localName, text);
        Assert.Contains("10", text);
    }

    [Fact]
    public async Task Agents_Json_ListsAgentRows()
    {
        var (app, paths, stdout, _) = TestApp.Create();
        var store = new SqliteUsageStore(paths.CacheDbPath);
        await store.InitializeAsync();
        await store.UpsertUsageFactsAsync(
        [
            new UsageFact
            {
                Day = "2026-12-01",
                Grain = UsageFactGrain.Full,
                Agent = "Claude Code",
                TotalTokens = 1200,
                CostUsd = 0.12m,
            },
        ]);

        Assert.Equal(0, await app.RunAsync(
            ["agents", "--from", "2026-12-01", "--to", "2026-12-01", "--json"], CancellationToken.None));

        var json = stdout.ToString();
        Assert.Contains("\"key\": \"Claude Code\"", json);
        Assert.Contains("\"totalTokens\": 1200", json);
    }
}
