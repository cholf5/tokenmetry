namespace Tokenmetry.Cli.Tests.Query;

using Tokenmetry.Core.Models;
using Tokenmetry.Infrastructure.Cache;

public sealed class SummaryDailyCommandTests
{
    [Fact]
    public async Task Daily_Json_ReportsRowsAndTotal()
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
                Model = "claude-sonnet-5",
                Project = "/p",
                InputTokens = 1000,
                OutputTokens = 200,
                TotalTokens = 1200,
                CostUsd = 0.12m,
            },
        ]);

        var code = await app.RunAsync(
            ["daily", "--from", "2026-12-01", "--to", "2026-12-01", "--json"], CancellationToken.None);

        Assert.Equal(0, code);
        var json = stdout.ToString();
        Assert.Contains("\"totalTokens\": 1200", json);
        Assert.Contains("\"costUsd\": 0.12", json);
    }

    [Fact]
    public async Task Daily_UnknownCost_IsNeverRenderedAsZero()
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
                Model = "unpriced-model",
                TotalTokens = 500,
                CostUsd = null,
            },
        ]);

        var code = await app.RunAsync(
            ["daily", "--from", "2026-12-01", "--to", "2026-12-01"], CancellationToken.None);

        Assert.Equal(0, code);
        var text = stdout.ToString();
        Assert.Contains("n/a", text);
        Assert.DoesNotContain("$0.0000", text);
    }

    [Fact]
    public async Task Query_WhenDatabaseMissing_PrintsGuidanceAndReturnsZero()
    {
        var (app, _, stdout, _) = TestApp.Create();

        Assert.Equal(0, await app.RunAsync(["daily"], CancellationToken.None));
        Assert.Contains("tkm scan", stdout.ToString());
    }
}
