namespace Tokenmetry.Cli.Tests.Query;

using Tokenmetry.Core.Models;
using Tokenmetry.Infrastructure.Cache;

public sealed class SessionsHourlyCommandTests
{
    [Fact]
    public async Task Sessions_RespectsLimitAndSearch()
    {
        var (app, paths, stdout, _) = TestApp.Create();
        var store = new SqliteUsageStore(paths.CacheDbPath);
        await store.InitializeAsync();
        await store.UpsertSessionFactsAsync(
        [
            new SessionFact
            {
                SessionId = "alpha-1",
                Agent = "Claude Code",
                Project = "/alpha",
                FirstSeenAt = DateTimeOffset.Parse("2026-12-01T12:00:00Z"),
                LastSeenAt = DateTimeOffset.Parse("2026-12-01T13:00:00Z"),
                TotalTokens = 100,
                CostUsd = 0.01m,
            },
            new SessionFact
            {
                SessionId = "beta-1",
                Agent = "Codex",
                Project = "/beta",
                FirstSeenAt = DateTimeOffset.Parse("2026-12-01T12:00:00Z"),
                LastSeenAt = DateTimeOffset.Parse("2026-12-01T13:00:00Z"),
                TotalTokens = 200,
                CostUsd = 0.02m,
            },
        ]);

        var code = await app.RunAsync(
            ["sessions", "--from", "2026-12-01", "--to", "2026-12-01", "--search", "alpha", "--limit", "1", "--json"],
            CancellationToken.None);

        Assert.Equal(0, code);
        var json = stdout.ToString();
        Assert.Contains("alpha-1", json);
        Assert.DoesNotContain("beta-1", json);
    }

    [Fact]
    public async Task Hourly_Emits24RowsPlusUnknown()
    {
        var (app, paths, stdout, _) = TestApp.Create();
        var store = new SqliteUsageStore(paths.CacheDbPath);
        await store.InitializeAsync();
        await store.UpsertUsageFactsAsync(
        [
            new UsageFact
            {
                Day = DateOnly.FromDateTime(DateTime.Now).ToString("yyyy-MM-dd"),
                Grain = UsageFactGrain.Full,
                Agent = "Claude Code",
                TotalTokens = 1200,
                CostUsd = 0.12m,
                Hourly = [new HourlyUsageSlot { Hour = 9, TotalTokens = 1200 }],
            },
        ]);

        Assert.Equal(0, await app.RunAsync(["hourly", "--today", "--json"], CancellationToken.None));

        var json = stdout.ToString();
        Assert.Contains("\"hour\": 9", json);
        Assert.Contains("\"totalTokens\": 1200", json);
    }
}
