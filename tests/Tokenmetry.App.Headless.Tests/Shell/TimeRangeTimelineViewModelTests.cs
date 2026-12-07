using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Tokenmetry.App.Controls;
using Tokenmetry.App.Localization;
using Tokenmetry.App.Services;
using Tokenmetry.App.ViewModels;
using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;
using Xunit;

namespace Tokenmetry.App.Headless.Tests.Shell;

/// <summary>
/// 自定义范围面板内的数据密度时间轴（P2）VM 契约：打开面板按非时间筛选加载无界日序列、
/// 按跨度选择日/周/月聚合、筛选变化失效缓存、拖动/键盘只改草稿（绝不触发查询或切档）。
/// </summary>
public class TimeRangeTimelineViewModelTests
{
    private sealed class FakeQueryService : IUsageQueryService
    {
        public List<UsageQueryFilter> DailyFilters { get; } = [];

        public IReadOnlyList<DailyUsagePoint> Daily { get; set; } = [];

        /// <summary>挂起下一次查询（序号防护/关闭丢弃用例）。</summary>
        public TaskCompletionSource<IReadOnlyList<DailyUsagePoint>>? Held { get; set; }

        /// <summary>下一次查询抛异常（失败保留旧条形用例）。</summary>
        public bool ThrowOnQuery { get; set; }

        public Task<IReadOnlyList<DailyUsagePoint>> GetDailySeriesAsync(UsageQueryFilter filter, CancellationToken ct = default)
        {
            DailyFilters.Add(filter);
            if (ThrowOnQuery)
            {
                throw new InvalidOperationException("query failed");
            }

            return Held?.Task ?? Task.FromResult(Daily);
        }

        public Task<UsageKpiResult> GetKpiAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult(new UsageKpiResult());

        public Task<IReadOnlyList<DimensionUsageRow>> GetAgentBreakdownAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DimensionUsageRow>>([]);

        public Task<IReadOnlyList<DimensionUsageRow>> GetModelBreakdownAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DimensionUsageRow>>([]);

        public Task<IReadOnlyList<string>> GetRawModelNamesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<DimensionUsageRow>> GetProjectBreakdownAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DimensionUsageRow>>([]);

        public Task<SessionListResult> GetSessionsAsync(SessionListQuery query, CancellationToken ct = default) =>
            Task.FromResult(new SessionListResult());

        public Task<HourlyDistributionResult> GetHourlyDistributionAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult(new HourlyDistributionResult());
    }

    private static DailyUsagePoint Point(string day, long tokens) => new()
    {
        Day = day,
        TotalTokens = tokens,
        HasData = true,
    };

    private static FilterStateService CreateFilters(int fromYear, int fromMonth, int fromDay, int toYear, int toMonth, int toDay)
    {
        var filters = new FilterStateService
        {
            CustomFromDate = new DateTimeOffset(fromYear, fromMonth, fromDay, 0, 0, 0, TimeSpan.Zero),
            CustomToDate = new DateTimeOffset(toYear, toMonth, toDay, 0, 0, 0, TimeSpan.Zero),
            TimeRange = TimeRangeOption.Custom,
        };
        return filters;
    }

    private static TimeRangePickerViewModel Create(FilterStateService filters, FakeQueryService query) =>
        new(filters, presets: null, usageQuery: query);

    [AvaloniaFact]
    public void Timeline_is_available_only_with_query_service()
    {
        var without = new TimeRangePickerViewModel(new FilterStateService(), presets: null);
        Assert.False(without.IsTimelineAvailable);

        var query = new FakeQueryService();
        var with = Create(new FilterStateService(), query);
        Assert.True(with.IsTimelineAvailable);

        // 共享 VM（顶栏 + 海报弹窗复用）构造/打开弹层本身不发起 I/O：只有 drill-in 面板真的打开才查。
        Assert.Empty(query.DailyFilters);
        with.RefreshForOpen();
        Assert.Empty(query.DailyFilters);
    }

    [AvaloniaFact]
    public async Task Opening_panel_loads_unbounded_series_with_current_filters()
    {
        var filters = CreateFilters(2026, 1, 1, 2026, 1, 10);
        filters.Agent = new AgentOption("Claude Code");
        var query = new FakeQueryService
        {
            Daily = [Point("2026-01-02", 100), Point("2026-01-05", 200)],
        };
        var vm = Create(filters, query);

        vm.OpenCustomPanelCommand.Execute(null);
        await vm.EnsureTimelineLoadedAsync();

        var filter = Assert.Single(query.DailyFilters);
        Assert.Null(filter.FromDay);
        Assert.Null(filter.ToDay);
        Assert.Equal("Claude Code", filter.Agent);

        Assert.False(vm.IsTimelineLoading);
        Assert.Equal(TimelineGranularity.Day, vm.TimelineBucketUnit);
        Assert.Equal(new DateTime(2026, 1, 1), vm.TimelineDomainStart);
        Assert.Equal(new DateTime(2026, 1, 10), vm.TimelineDomainEnd);
        Assert.Equal(10, vm.TimelineBars.Count);

        Assert.Equal(100, vm.TimelineBars.Single(b => b.Start == new DateOnly(2026, 1, 2)).Tokens);
        Assert.Equal(200, vm.TimelineBars.Single(b => b.Start == new DateOnly(2026, 1, 5)).Tokens);
        Assert.False(vm.TimelineBars.Single(b => b.Start == new DateOnly(2026, 1, 3)).HasData);
    }

    [AvaloniaFact]
    public async Task Long_spans_aggregate_weekly_then_monthly()
    {
        var weeklyFilters = CreateFilters(2024, 1, 1, 2025, 2, 4);
        var weekly = new FakeQueryService
        {
            Daily = [Point("2024-01-01", 10), Point("2024-01-03", 20), Point("2024-01-10", 30)],
        };
        var weeklyVm = Create(weeklyFilters, weekly);
        weeklyVm.OpenCustomPanelCommand.Execute(null);
        await weeklyVm.EnsureTimelineLoadedAsync();

        Assert.Equal(TimelineGranularity.Week, weeklyVm.TimelineBucketUnit);
        // 首桶 2024-01-01（周一）– 2024-01-07：01-01 + 01-03 合计 30；第二桶 01-08..14 收 01-10 的 30。
        var firstWeek = weeklyVm.TimelineBars[0];
        Assert.Equal(new DateOnly(2024, 1, 1), firstWeek.Start);
        Assert.Equal(new DateOnly(2024, 1, 7), firstWeek.End);
        Assert.Equal(30, firstWeek.Tokens);
        Assert.Equal(30, weeklyVm.TimelineBars[1].Tokens);
        Assert.Equal(new DateOnly(2025, 2, 4), weeklyVm.TimelineBars[^1].End);

        var monthlyFilters = CreateFilters(2024, 1, 1, 2026, 3, 31);
        var monthly = new FakeQueryService
        {
            Daily = [Point("2024-01-15", 10), Point("2024-02-10", 20)],
        };
        var monthlyVm = Create(monthlyFilters, monthly);
        monthlyVm.OpenCustomPanelCommand.Execute(null);
        await monthlyVm.EnsureTimelineLoadedAsync();

        Assert.Equal(TimelineGranularity.Month, monthlyVm.TimelineBucketUnit);
        var january = monthlyVm.TimelineBars[0];
        Assert.Equal(new DateOnly(2024, 1, 1), january.Start);
        Assert.Equal(new DateOnly(2024, 1, 31), january.End);
        Assert.Equal(10, january.Tokens);
        Assert.Equal(20, monthlyVm.TimelineBars[1].Tokens);
        Assert.Equal(new DateOnly(2026, 3, 31), monthlyVm.TimelineBars[^1].End);
    }

    [AvaloniaFact]
    public async Task Leap_day_lands_in_its_own_daily_bucket()
    {
        var filters = CreateFilters(2024, 2, 28, 2024, 3, 2);
        var query = new FakeQueryService { Daily = [Point("2024-02-29", 42)] };
        var vm = Create(filters, query);

        vm.OpenCustomPanelCommand.Execute(null);
        await vm.EnsureTimelineLoadedAsync();

        Assert.Equal(TimelineGranularity.Day, vm.TimelineBucketUnit);
        Assert.Equal(4, vm.TimelineBars.Count);
        var leap = vm.TimelineBars.Single(b => b.Start == new DateOnly(2024, 2, 29));
        Assert.True(leap.HasData);
        Assert.Equal(42, leap.Tokens);
        Assert.Equal(new DateOnly(2024, 2, 29), leap.End);
    }

    [AvaloniaFact]
    public async Task Non_time_filter_change_invalidates_cache_and_reloads_once()
    {
        var filters = CreateFilters(2026, 1, 1, 2026, 1, 10);
        var query = new FakeQueryService { Daily = [Point("2026-01-02", 100)] };
        var vm = Create(filters, query);

        vm.OpenCustomPanelCommand.Execute(null);
        await vm.EnsureTimelineLoadedAsync();
        Assert.Single(query.DailyFilters);

        filters.Agent = new AgentOption("Codex");

        Assert.Equal(2, query.DailyFilters.Count);
        Assert.Equal("Codex", query.DailyFilters[^1].Agent);
        Assert.Null(query.DailyFilters[^1].FromDay);
        Assert.Null(query.DailyFilters[^1].ToDay);

        // 其它非时间维同样触发失效重查（签名包含 Agent/Model/Project/Device/Host）。
        filters.Model = new ModelFilterOption("claude-x");
        Assert.Equal(3, query.DailyFilters.Count);
        Assert.Equal("claude-x", query.DailyFilters[^1].Model);

        filters.Project = new ProjectFilterOption("/repo");
        Assert.Equal(4, query.DailyFilters.Count);
        Assert.Equal("/repo", query.DailyFilters[^1].Project);

        filters.Host = new HostFilterOption("Cindy");
        Assert.Equal(5, query.DailyFilters.Count);
        Assert.Equal("Cindy", query.DailyFilters[^1].Host);

        // 签名已缓存：重复打开/等待不产生额外查询。
        await vm.EnsureTimelineLoadedAsync();
        Assert.Equal(5, query.DailyFilters.Count);
    }

    [AvaloniaFact]
    public async Task Timeline_query_uses_device_resolution_and_never_carries_time_window()
    {
        var filters = new FilterStateService
        {
            IsSyncEnabled = true,
            LocalDeviceId = "self",
            Device = new DeviceFilterOption("peer"),
        };
        var query = new FakeQueryService { Daily = [Point("2026-01-02", 100)] };
        var vm = Create(filters, query);

        vm.OpenCustomPanelCommand.Execute(null);
        await vm.EnsureTimelineLoadedAsync();

        var merged = Assert.Single(query.DailyFilters);
        Assert.Equal("peer", merged.Device);
        Assert.Null(merged.FromDay);
        Assert.Null(merged.ToDay);

        // 同步关闭 → Device 走同一 ResolveDevice 收口（强制本机 id），并触发一次失效重查。
        filters.IsSyncEnabled = false;

        Assert.Equal(2, query.DailyFilters.Count);
        Assert.Equal("self", query.DailyFilters[^1].Device);
        Assert.Null(query.DailyFilters[^1].FromDay);
        Assert.Null(query.DailyFilters[^1].ToDay);
    }

    [AvaloniaFact]
    public async Task Timeline_selection_writes_draft_without_query_or_range_switch()
    {
        var filters = new FilterStateService();
        var query = new FakeQueryService { Daily = [Point("2026-01-02", 100)] };
        var vm = Create(filters, query);

        vm.OpenCustomPanelCommand.Execute(null);
        await vm.EnsureTimelineLoadedAsync();
        Assert.Single(query.DailyFilters);

        var querySignals = 0;
        filters.PropertyChanged += (_, e) =>
        {
            if (FilterStateService.AffectsQueries(e.PropertyName))
            {
                querySignals++;
            }
        };

        var draftChanged = 0;
        vm.DraftRangeChanged += (_, _) => draftChanged++;

        vm.SetDraftFromTimeline(new DateTime(2026, 1, 3), new DateTime(2026, 1, 6));

        Assert.Equal(new DateTime(2026, 1, 3), vm.DraftFromDate);
        Assert.Equal(new DateTime(2026, 1, 6), vm.DraftToDate);
        Assert.Equal("2026-01-03", vm.DraftFromText);
        Assert.Equal("2026-01-06", vm.DraftToText);
        Assert.Equal(1, draftChanged);
        Assert.Equal(0, querySignals);
        Assert.Single(query.DailyFilters);
        Assert.False(filters.IsCustomRange);
    }

    [AvaloniaTheory]
    [InlineData(1, TimelineGranularity.Day)]
    [InlineData(365, TimelineGranularity.Day)]
    [InlineData(366, TimelineGranularity.Day)]
    [InlineData(367, TimelineGranularity.Week)]
    [InlineData(730, TimelineGranularity.Week)]
    [InlineData(731, TimelineGranularity.Month)]
    public async Task Aggregation_thresholds_follow_span(int spanDays, TimelineGranularity expectedUnit)
    {
        var start = new DateOnly(2024, 1, 1);
        var end = start.AddDays(spanDays - 1);
        var filters = CreateFilters(start.Year, start.Month, start.Day, end.Year, end.Month, end.Day);
        var query = new FakeQueryService
        {
            Daily = [Point(end.ToString("yyyy-MM-dd"), 100)],
        };
        var vm = Create(filters, query);

        vm.OpenCustomPanelCommand.Execute(null);
        await vm.EnsureTimelineLoadedAsync();

        Assert.Equal(expectedUnit, vm.TimelineBucketUnit);
        Assert.NotEmpty(vm.TimelineBars);
        Assert.Equal(start, vm.TimelineBars[0].Start);
        Assert.Equal(end, vm.TimelineBars[^1].End);
        Assert.Equal(100, vm.TimelineBars.Sum(b => b.Tokens));
    }

    [AvaloniaFact]
    public async Task Zero_token_data_does_not_break_aggregation()
    {
        var filters = CreateFilters(2026, 1, 1, 2026, 1, 3);
        var query = new FakeQueryService
        {
            Daily = [new DailyUsagePoint { Day = "2026-01-02", TotalTokens = 0, HasData = true }],
        };
        var vm = Create(filters, query);

        vm.OpenCustomPanelCommand.Execute(null);
        await vm.EnsureTimelineLoadedAsync();

        var bucket = vm.TimelineBars.Single(b => b.Start == new DateOnly(2026, 1, 2));
        Assert.True(bucket.HasData);
        Assert.Equal(0, bucket.Tokens);
        Assert.Equal(0, vm.TimelineBars.Sum(b => b.Tokens));
    }

    [AvaloniaFact]
    public async Task Monthly_buckets_are_split_by_year_and_partial_edges_are_clipped()
    {
        // 2024-01-15..2026-02-10 = 758 天 → 月聚合；跨年 12 月/1 月必须分桶，首尾残桶按可视域裁剪。
        var filters = CreateFilters(2024, 1, 15, 2026, 2, 10);
        var query = new FakeQueryService
        {
            Daily =
            [
                Point("2024-01-20", 50),
                Point("2025-12-20", 100),
                Point("2026-01-05", 200),
            ],
        };
        var vm = Create(filters, query);

        vm.OpenCustomPanelCommand.Execute(null);
        await vm.EnsureTimelineLoadedAsync();

        Assert.Equal(TimelineGranularity.Month, vm.TimelineBucketUnit);

        // 首残桶：从可视域起点裁到月末，求和只含桶内数据。
        var first = vm.TimelineBars[0];
        Assert.Equal(new DateOnly(2024, 1, 15), first.Start);
        Assert.Equal(new DateOnly(2024, 1, 31), first.End);
        Assert.Equal(50, first.Tokens);

        // 2025-12 与 2026-01 是两个独立桶（不能按“月序号”合并跨年同月）。
        var december = vm.TimelineBars.Single(b => b.Start == new DateOnly(2025, 12, 1));
        Assert.Equal(new DateOnly(2025, 12, 31), december.End);
        Assert.Equal(100, december.Tokens);

        var january = vm.TimelineBars.Single(b => b.Start == new DateOnly(2026, 1, 1));
        Assert.Equal(new DateOnly(2026, 1, 31), january.End);
        Assert.Equal(200, january.Tokens);

        // 尾残桶：裁到可视域终点；无数据日子不伪造 HasData。
        var last = vm.TimelineBars[^1];
        Assert.Equal(new DateOnly(2026, 2, 1), last.Start);
        Assert.Equal(new DateOnly(2026, 2, 10), last.End);
        Assert.False(last.HasData);
        Assert.Equal(0, last.Tokens);
    }

    [AvaloniaFact]
    public async Task Language_switch_does_not_invalidate_or_reload_timeline()
    {
        var filters = CreateFilters(2026, 1, 1, 2026, 1, 10);
        var query = new FakeQueryService { Daily = [Point("2026-01-02", 100)] };
        var vm = Create(filters, query);

        var originalLanguage = Translations.Instance.CurrentLanguage;
        try
        {
            vm.OpenCustomPanelCommand.Execute(null);
            await vm.EnsureTimelineLoadedAsync();
            Assert.Single(query.DailyFilters);

            Translations.Instance.SetLanguage(
                originalLanguage == AppLanguage.English ? AppLanguage.SimplifiedChinese : AppLanguage.English);

            Assert.Single(query.DailyFilters);
            Assert.NotEmpty(vm.TimelineBars);
        }
        finally
        {
            Translations.Instance.SetLanguage(originalLanguage);
        }
    }

    [AvaloniaFact]
    public async Task Closing_panel_discards_in_flight_response_and_reopening_requeries()
    {
        var filters = CreateFilters(2026, 1, 1, 2026, 1, 10);
        var held = new TaskCompletionSource<IReadOnlyList<DailyUsagePoint>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var query = new FakeQueryService { Held = held };
        var vm = Create(filters, query);

        vm.OpenCustomPanelCommand.Execute(null);
        Assert.True(vm.IsTimelineLoading);
        Assert.Single(query.DailyFilters);

        vm.ResetCustomPanel();
        Assert.False(vm.IsTimelineLoading);

        // 关闭后旧响应才到达：按代丢弃，不写进共享实例。
        held.SetResult([Point("2026-01-02", 100)]);
        await Task.Delay(100);
        Assert.Empty(vm.TimelineBars);

        query.Held = null;
        query.Daily = [Point("2026-01-02", 100)];
        vm.OpenCustomPanelCommand.Execute(null);
        await vm.EnsureTimelineLoadedAsync();

        Assert.Equal(2, query.DailyFilters.Count);
        Assert.NotEmpty(vm.TimelineBars);
    }

    [AvaloniaFact]
    public async Task Collection_refresh_invalidates_and_reloads_open_timeline()
    {
        var filters = CreateFilters(2026, 1, 1, 2026, 1, 10);
        var query = new FakeQueryService { Daily = [Point("2026-01-02", 100)] };
        var vm = Create(filters, query);

        vm.OpenCustomPanelCommand.Execute(null);
        await vm.EnsureTimelineLoadedAsync();
        Assert.Single(query.DailyFilters);
        Assert.NotEmpty(vm.TimelineBars);

        // 模拟后台采集完成：共享 VM 清签名，面板开着 → 立即重查一轮。
        vm.InvalidateTimelineSnapshot();

        Assert.Equal(2, query.DailyFilters.Count);
        await vm.EnsureTimelineLoadedAsync();
        Assert.Equal(2, query.DailyFilters.Count); // 重查后签名已重新缓存
        Assert.NotEmpty(vm.TimelineBars);
    }

    [AvaloniaFact]
    public async Task Collection_refresh_while_closed_defers_reload_to_next_open()
    {
        var filters = CreateFilters(2026, 1, 1, 2026, 1, 10);
        var query = new FakeQueryService { Daily = [Point("2026-01-02", 100)] };
        var vm = Create(filters, query);

        vm.OpenCustomPanelCommand.Execute(null);
        await vm.EnsureTimelineLoadedAsync();
        Assert.Single(query.DailyFilters);

        vm.ResetCustomPanel();
        vm.InvalidateTimelineSnapshot();
        Assert.Single(query.DailyFilters); // 面板关着：只清缓存，不立即 I/O

        vm.OpenCustomPanelCommand.Execute(null);
        await vm.EnsureTimelineLoadedAsync();
        Assert.Equal(2, query.DailyFilters.Count);
    }

    [AvaloniaFact]
    public async Task Query_failure_keeps_previous_successful_bars()
    {
        var filters = CreateFilters(2026, 1, 1, 2026, 1, 10);
        var query = new FakeQueryService { Daily = [Point("2026-01-02", 100)] };
        var vm = Create(filters, query);

        vm.OpenCustomPanelCommand.Execute(null);
        await vm.EnsureTimelineLoadedAsync();
        var bars = vm.TimelineBars;
        Assert.NotEmpty(bars);

        // 第二次读取失败：保留上一轮成功条形，不清空成“无数据”，不冒泡。
        query.ThrowOnQuery = true;
        vm.InvalidateTimelineSnapshot();

        Assert.Equal(2, query.DailyFilters.Count);
        Assert.Same(bars, vm.TimelineBars);
        Assert.False(vm.IsTimelineLoading);
    }

    [AvaloniaFact]
    public async Task First_load_failure_stays_empty_without_throwing()
    {
        var filters = CreateFilters(2026, 1, 1, 2026, 1, 10);
        var query = new FakeQueryService { ThrowOnQuery = true };
        var vm = Create(filters, query);

        vm.OpenCustomPanelCommand.Execute(null);
        await Task.Yield(); // 打开触发的首次加载（同步 fake 已抛错并被吞掉）

        Assert.NotEmpty(query.DailyFilters);
        Assert.Empty(vm.TimelineBars);
        Assert.False(vm.IsTimelineLoading);

        // 失败不缓存签名：下一次显式 Ensure 会重试（失败仍不冒泡、保持空态）。
        await vm.EnsureTimelineLoadedAsync();
        Assert.Equal(2, query.DailyFilters.Count);
        Assert.Empty(vm.TimelineBars);
    }
}
