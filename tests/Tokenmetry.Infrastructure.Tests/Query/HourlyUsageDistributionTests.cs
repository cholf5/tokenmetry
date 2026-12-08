namespace Tokenmetry.Infrastructure.Tests.Query;

using Microsoft.Data.Sqlite;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Services;
using Tokenmetry.Infrastructure.Cache;

/// <summary>
/// 单日趋势的小时分布（按用量发生时间归桶）：facts 行内小时槽聚合、残差与 KPI 对账、
/// 维度筛选，以及旧数据（没有小时槽）退回会话开始归因的过渡行为。
/// </summary>
public class HourlyUsageDistributionTests : IAsyncLifetime
{
    private string _dbPath = null!;
    private SqliteUsageStore _store = null!;
    private UsageQueryService _service = null!;

    public async Task InitializeAsync()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"tokenmetry-hourly-{Guid.NewGuid():N}.db");
        _store = new SqliteUsageStore(_dbPath);
        await _store.InitializeAsync();
        _service = new UsageQueryService(_store, TimeZoneInfo.Utc);
    }

    public async Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(_dbPath))
        {
            try
            {
                File.Delete(_dbPath);
            }
            catch (IOException)
            {
                // 临时库删不掉不影响测试结论
            }
        }

        await Task.CompletedTask;
    }

    [Fact]
    public async Task Record_timestamp_distribution_sums_with_residual_to_kpi_total()
    {
        await _store.UpsertUsageFactsAsync(
        [
            Fact("2026-03-10", "claude-sonnet-4", totalTokens: 1000, costUsd: 1.5m, hourly:
            [
                Slot(9, 600, cost: 1.0m),
                Slot(14, 300, cost: 0.5m),
            ]),
            // 没有小时槽：模拟日粒度来源 / CLI 日合计 / 旧版本写入的行
            Fact("2026-03-11", "claude-sonnet-4", totalTokens: 500, costUsd: null, hourly: null),
        ]);

        var filter = new UsageQueryFilter { FromDay = "2026-03-10", ToDay = "2026-03-11" };
        var result = await _service.GetHourlyUsageDistributionAsync(filter);
        var daily = await _service.GetDailySeriesAsync(filter);

        result.Attribution.Should().Be(HourlyAttributionMode.RecordTimestamp);
        result.Hours.Should().HaveCount(24);
        result.Hours[9].TotalTokens.Should().Be(600);
        result.Hours[14].TotalTokens.Should().Be(300);
        result.Hours[9].Cost.KnownCostUsd.Should().Be(1.0m);
        result.Hours[14].Cost.KnownCostUsd.Should().Be(0.5m);
        result.UnknownTotalTokens.Should().Be(600, "残差 = 窗口 facts 总量 1500 − 小时槽加总 900");

        var hourlyTotal = result.Hours.Sum(hour => hour.TotalTokens);
        var kpiTotal = daily.Sum(point => point.TotalTokens);
        (hourlyTotal + result.UnknownTotalTokens).Should().Be(
            kpiTotal,
            "曲线加总 + 未归集残差必须与日序列/KPI 的窗口总量精确对账");
    }

    [Fact]
    public async Task Record_timestamp_distribution_respects_dimension_filters()
    {
        await _store.UpsertUsageFactsAsync(
        [
            Fact("2026-03-10", "claude-sonnet-4", totalTokens: 1000, costUsd: 1m, hourly: [Slot(9, 600, 1m), Slot(14, 400, 0m)]),
            Fact("2026-03-10", "claude-opus-4", totalTokens: 700, costUsd: 2m, hourly: [Slot(9, 700, 2m)]),
        ]);

        var byModel = await _service.GetHourlyUsageDistributionAsync(new UsageQueryFilter
        {
            FromDay = "2026-03-10",
            ToDay = "2026-03-10",
            Model = "claude-opus-4",
        });

        byModel.Hours[9].TotalTokens.Should().Be(700);
        byModel.Hours[14].TotalTokens.Should().Be(0);
        byModel.UnknownTotalTokens.Should().Be(0);
    }

    [Fact]
    public async Task Rows_without_hourly_slots_fall_back_to_session_start_attribution()
    {
        // 旧库 / 远端未升级设备：行里没有小时槽。用会话开始归因保住曲线，并如实标注口径。
        await _store.UpsertUsageFactsAsync(
        [
            Fact("2026-03-12", "claude-sonnet-4", totalTokens: 700, costUsd: 1m, hourly: null),
        ]);
        await _store.UpsertSessionFactsAsync(
        [
            new SessionFact
            {
                SessionId = "s1",
                Agent = "Claude Code",
                Project = "p",
                DominantModel = "claude-sonnet-4",
                FirstSeenAt = new DateTimeOffset(2026, 3, 12, 9, 30, 0, TimeSpan.Zero),
                LastSeenAt = new DateTimeOffset(2026, 3, 12, 10, 0, 0, TimeSpan.Zero),
                TotalTokens = 700,
                CostUsd = 1m,
            },
        ]);

        var result = await _service.GetHourlyUsageDistributionAsync(new UsageQueryFilter
        {
            FromDay = "2026-03-12",
            ToDay = "2026-03-12",
        });

        result.Attribution.Should().Be(HourlyAttributionMode.SessionStart);
        result.Hours[9].TotalTokens.Should().Be(700);
        result.Hours[9].SessionCount.Should().Be(1);
        result.UnknownTotalTokens.Should().Be(0);
    }

    [Fact]
    public async Task Unknown_cost_hour_is_visible_without_being_folded_to_zero()
    {
        await _store.UpsertUsageFactsAsync(
        [
            Fact("2026-03-10", "unpriced-model", totalTokens: 400, costUsd: null, hourly:
            [
                new HourlyUsageSlot { Hour = 11, TotalTokens = 400, KnownCostUsd = null, HasUnknownCost = true },
            ]),
        ]);

        var result = await _service.GetHourlyUsageDistributionAsync(new UsageQueryFilter
        {
            FromDay = "2026-03-10",
            ToDay = "2026-03-10",
        });

        result.Hours[11].Cost.KnownCostUsd.Should().BeNull();
        result.Hours[11].Cost.HasUnknownCost.Should().BeTrue();
    }

    private static UsageFact Fact(
        string day,
        string model,
        long totalTokens,
        decimal? costUsd,
        List<HourlyUsageSlot>? hourly) => new()
    {
        Day = day,
        Grain = UsageFactGrain.Full,
        Agent = "Claude Code",
        Model = model,
        Project = "p",
        TotalTokens = totalTokens,
        InputTokens = totalTokens,
        CostUsd = costUsd,
        Hourly = hourly,
    };

    private static HourlyUsageSlot Slot(int hour, long totalTokens, decimal? cost) => new()
    {
        Hour = hour,
        TotalTokens = totalTokens,
        InputTokens = totalTokens,
        KnownCostUsd = cost,
    };
}
