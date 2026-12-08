using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tokenmetry.App.Controls;
using Tokenmetry.App.Localization;
using Tokenmetry.App.ViewModels;
using Tokenmetry.App.Views;
using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Services;
using Tokenmetry.Infrastructure.Cache;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Tokenmetry.App.Headless.Tests.Shell;

/// <summary>
/// D-015/Q-011 状态栏快捷信息窗内容层的 headless 验证（真实 App.axaml + Semi 宿主）：
/// TC-001 渲染（Idle 数字与构成占比 / 注入速率 → Active banner / 速率窗口外降级 / 无数据诚实空态）；
/// Q-011/Q-017 异常归位（注入异常 → 头部警示徽章，banner 仍为实时速率——Warn 不再抢占 banner；
/// Q-017 起徽章从 KPI 花费格迁头部品牌/状态之后，KPI 三格同字号同列宽）；
/// TC-002 切语言重译（LiveText 经视图 CurrentLanguage 订阅重算，B-007 约定）；
/// 令牌纪律断言（StatusPopoverView.axaml 剔除注释后零硬编码色值）。
/// VM 绑定对账口径：期望值一律用与实现同源的函数计算（TrendChart.FormatCompactTokens /
/// OverviewViewModel.FormatCost / Translations 串），不断言具体语言文案。
/// </summary>
public class StatusPopoverTests
{
    // ── stub 查询服务（fixture 原型同款数值；agents 可变供速率差值配对）──

    private sealed class StubQueryService : IUsageQueryService
    {
        public UsageKpiResult Kpi { get; set; } = new();

        public IReadOnlyList<DailyUsagePoint> Daily { get; set; } = Array.Empty<DailyUsagePoint>();

        public IReadOnlyList<DimensionUsageRow> Agents { get; set; } = Array.Empty<DimensionUsageRow>();

        public IReadOnlyList<DimensionUsageRow> Models { get; set; } = Array.Empty<DimensionUsageRow>();

        public IReadOnlyList<SessionListRow> Sessions { get; set; } = Array.Empty<SessionListRow>();

        public Task<UsageKpiResult> GetKpiAsync(UsageQueryFilter filter, CancellationToken ct = default) => Task.FromResult(Kpi);

        public Task<IReadOnlyList<DailyUsagePoint>> GetDailySeriesAsync(UsageQueryFilter filter, CancellationToken ct = default) => Task.FromResult(Daily);

        public Task<IReadOnlyList<DimensionUsageRow>> GetAgentBreakdownAsync(UsageQueryFilter filter, CancellationToken ct = default) => Task.FromResult(Agents);

        public Task<IReadOnlyList<DimensionUsageRow>> GetModelBreakdownAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult(Models);

        public Task<IReadOnlyList<string>> GetRawModelNamesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<DimensionUsageRow>> GetProjectBreakdownAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DimensionUsageRow>>(Array.Empty<DimensionUsageRow>());

        public Task<SessionListResult> GetSessionsAsync(SessionListQuery query, CancellationToken ct = default) =>
            Task.FromResult(new SessionListResult { Rows = Sessions });

        public Task<HourlyDistributionResult> GetHourlyDistributionAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult(new HourlyDistributionResult());
    }

    private static readonly DateTimeOffset T0 = new(2026, 10, 17, 12, 0, 0, TimeSpan.Zero);

    private static UsageKpiResult FixtureKpi() => new()
    {
        TotalTokens = 42381,
        Cost = new AggregatedCost(12.46m, false),
        SessionCount = 18,
        CacheReadShare = 0.68m,
    };

    private static IReadOnlyList<DailyUsagePoint> FixtureDaily() =>
    [
        new DailyUsagePoint
        {
            Day = "2026-10-17",
            InputTokens = 26843,
            OutputTokens = 13124,
            CacheReadTokens = 2414,
            TotalTokens = 42381,
            HasData = true,
        },
    ];

    private static IReadOnlyList<DimensionUsageRow> FixtureAgents() =>
    [
        Agent("Claude Code", 20624, 4.12m),
        Agent("Codex", 13582, 2.86m),
        Agent("Cursor", 5261, 1.10m),
        Agent("GitHub Copilot", 2914, 0.55m),
    ];

    private static DimensionUsageRow Agent(string key, long tokens, decimal knownCost) => new()
    {
        Key = key,
        TotalTokens = tokens,
        TokenShare = tokens / 42381m,
        Cost = new AggregatedCost(knownCost, false),
    };

    private static DimensionUsageRow Model(string key, AggregatedCost cost, decimal? costShare, long tokens) => new()
    {
        Key = key,
        TotalTokens = tokens,
        Cost = cost,
        CostShare = costShare,
    };

    // ── TC-001: 三态渲染 ──

    /// <summary>P0-2c 回归锁：弹层重查必须经复合快照入口——五个分量方法零消费（stub 恒空），
    /// KPI/构成/Agent 行全部来自 GetOverviewSnapshotAsync 的快照；最近会话探针仍单独走 GetSessionsAsync。</summary>
    [AvaloniaFact]
    public async Task Reload_populates_from_composite_snapshot_query()
    {
        var stub = new SnapshotOnlyStub();
        var vm = new StatusPopoverViewModel(stub, null, new DateRangeService());

        await vm.ReloadAsync();

        // KPI 来自复合快照（zh 万档紧凑格式：4.2381万 → 一位小数 4.24万）。
        Assert.Equal("4.24万", vm.TodayTokensText);
        Assert.NotEmpty(vm.TopAgents!);
        Assert.Equal(0, stub.IndividualMethodCalls);
    }

    /// <summary>只有复合快照产数据的查询桩：五个分量方法返回空值并记账；GetSessionsAsync 照常供最近活动探针。</summary>
    private sealed class SnapshotOnlyStub : IUsageQueryService
    {
        public int IndividualMethodCalls { get; private set; }

        public Task<OverviewPageSnapshot> GetOverviewSnapshotAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult(new OverviewPageSnapshot
            {
                Kpi = new UsageKpiResult { TotalTokens = 42_381, Cost = new AggregatedCost(12.46m, false) },
                Daily = [new DailyUsagePoint { Day = "2026-10-17", TotalTokens = 42_381, InputTokens = 26_843, OutputTokens = 13_124, CacheReadTokens = 2_414, HasData = true }],
                Agents = [new DimensionUsageRow { Key = "Claude Code", TotalTokens = 20_624, SessionCount = 4 }],
                Models = [new DimensionUsageRow { Key = "claude-sonnet-4", TotalTokens = 20_624 }],
                Projects = [],
            });

        public Task<UsageKpiResult> GetKpiAsync(UsageQueryFilter filter, CancellationToken ct = default) => CountEmpty();

        public Task<IReadOnlyList<DailyUsagePoint>> GetDailySeriesAsync(UsageQueryFilter filter, CancellationToken ct = default) => CountDaily();

        public Task<IReadOnlyList<DimensionUsageRow>> GetAgentBreakdownAsync(UsageQueryFilter filter, CancellationToken ct = default) => CountRows();

        public Task<IReadOnlyList<DimensionUsageRow>> GetModelBreakdownAsync(UsageQueryFilter filter, CancellationToken ct = default) => CountRows();

        public Task<IReadOnlyList<string>> GetRawModelNamesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<DimensionUsageRow>> GetProjectBreakdownAsync(UsageQueryFilter filter, CancellationToken ct = default) => CountRows();

        public Task<SessionListResult> GetSessionsAsync(SessionListQuery query, CancellationToken ct = default) =>
            Task.FromResult(new SessionListResult
            {
                Rows = [new SessionListRow { SessionId = "s1", Agent = "Claude Code", LastSeenAt = DateTimeOffset.Now }],
            });

        public Task<HourlyDistributionResult> GetHourlyDistributionAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult(new HourlyDistributionResult());

        private Task<UsageKpiResult> CountEmpty()
        {
            IndividualMethodCalls++;
            return Task.FromResult(new UsageKpiResult());
        }

        private Task<IReadOnlyList<DailyUsagePoint>> CountDaily()
        {
            IndividualMethodCalls++;
            return Task.FromResult<IReadOnlyList<DailyUsagePoint>>([]);
        }

        private Task<IReadOnlyList<DimensionUsageRow>> CountRows()
        {
            IndividualMethodCalls++;
            return Task.FromResult<IReadOnlyList<DimensionUsageRow>>([]);
        }
    }

    [AvaloniaFact]
    public async Task Reload_populates_kpi_segments_and_top_agents()
    {
        // 最近活动时刻取相对当前时间（当日判定随真实日历；固定时刻会在跨零点后变"昨日"）
        var lastSeen = DateTimeOffset.Now;
        var stub = new StubQueryService
        {
            Kpi = FixtureKpi(),
            Daily = FixtureDaily(),
            Agents = FixtureAgents(),
            Sessions = [Session("Claude Code", lastSeen)],
        };
        var vm = new StatusPopoverViewModel(stub, null, new DateRangeService());

        await vm.ReloadAsync();

        // KPI 三格（与实现同源口径计算期望值）
        Assert.Equal(TrendChart.FormatCompactTokens(42381), vm.TodayTokensText);
        Assert.Equal(OverviewViewModel.FormatCost(new AggregatedCost(12.46m, false)), vm.TodayCostText);
        Assert.Equal(OverviewViewModel.FormatShare(0.68m), vm.CacheShareText);
        Assert.False(vm.IsNoData);

        // 构成条三段：26843 / 13124 / 2414（和 = 42381）
        var total = 42381d;
        Assert.Equal(3, vm.SegmentShares.Count);
        Assert.Equal(26843 / total * 100, vm.SegmentShares[0], 6);
        Assert.Equal(13124 / total * 100, vm.SegmentShares[1], 6);
        Assert.Equal(2414 / total * 100, vm.SegmentShares[2], 6);
        Assert.Equal("26,843", vm.InputTokensText);
        Assert.Equal((26843 / total * 100).ToString("F1", CultureInfo.InvariantCulture) + "%", vm.InputShareText);
        Assert.Equal("13,124", vm.OutputTokensText);
        Assert.Equal("2,414", vm.CacheTokensText);

        // Top4 行：右列「紧凑 tokens / 价格」（修正项 2，同源组合）+ bar（token 占比）+
        // 副题（无速率差值 → 最近活动降级）
        Assert.Equal(4, vm.TopAgents!.Count);
        var first = vm.TopAgents[0];
        Assert.Equal("Claude Code", first.Name);
        Assert.Equal(
            TrendChart.FormatCompactTokens(20624) + " / " + OverviewViewModel.FormatCost(new AggregatedCost(4.12m, false)),
            first.TokensCostText);
        Assert.Equal((double)(20624 / 42381m * 100m), first.BarValue, 6);
        Assert.Equal(
            string.Format(Translations.Instance.PopoverRowLastActiveFormat, lastSeen.LocalDateTime),
            first.Subtitle);
        Assert.False(first.BarValue < 0);

        // 三态：仅基线 → Idle、无 banner
        Assert.Equal(StatusPopoverState.Idle, vm.State);
        Assert.False(vm.IsBannerVisible);
    }

    [AvaloniaFact]
    public async Task Rate_rounds_drive_active_banner_with_agent_attribution()
    {
        var stub = new StubQueryService
        {
            Kpi = FixtureKpi(),
            Daily = FixtureDaily(),
            Agents = FixtureAgents(),
        };
        var vm = new StatusPopoverViewModel(stub, null, new DateRangeService());
        vm.HandleTodayTokensRound(42381, T0); // 轮次基线（首轮无速率；不可见不触发重查）
        await vm.ReloadAsyncAt(T0);           // 快照 1 @ T0

        // 本轮回写：今日 +3200 tokens（Claude Code 独增），间隔 60s（速率窗口内）
        stub.Agents =
        [
            Agent("Claude Code", 20624 + 3200, 4.12m),
            Agent("Codex", 13582, 2.86m),
            Agent("Cursor", 5261, 1.10m),
            Agent("GitHub Copilot", 2914, 0.55m),
        ];
        vm.HandleTodayTokensRound(42381 + 3200, T0.AddSeconds(60));
        await vm.ReloadAsyncAt(T0.AddSeconds(60)); // 快照 2 @ T0+60s → 分 Agent 速率成立 → 归属回写

        Assert.Equal(StatusPopoverState.Active, vm.State);
        Assert.True(vm.IsBannerVisible);
        Assert.Contains("Claude Code", vm.BannerTitle);
        // 3200 tokens / 1min = 3.2K/min（与实现同源格式化）
        Assert.Contains(
            string.Format(Translations.Instance.PopoverActiveBannerSubtitleFormat, "3.2K/min"),
            vm.BannerSubtitle);
        // Agent 行副题切到速率口径
        Assert.Equal(
            string.Format(Translations.Instance.PopoverRowRateFormat, "3.2K/min"),
            vm.TopAgents![0].Subtitle);
    }

    [AvaloniaFact]
    public void Quiet_round_clears_active_banner_and_later_growth_reactivates()
    {
        // 两态机的生命周期：Active 只能由下一轮取样翻回 Idle。今日总量不变的一轮（没有 Agent 在
        // 干活）差值 ≤0 → 无速率 → 横幅收起；再来增量照常点亮。
        var vm = new StatusPopoverViewModel(new StubQueryService(), null, new DateRangeService());

        vm.HandleTodayTokensRound(42381, T0);
        vm.HandleTodayTokensRound(42381 + 3200, T0.AddSeconds(60));
        Assert.Equal(StatusPopoverState.Active, vm.State);
        Assert.True(vm.IsBannerVisible);

        vm.HandleTodayTokensRound(42381 + 3200, T0.AddSeconds(120));
        Assert.Equal(StatusPopoverState.Idle, vm.State);
        Assert.False(vm.IsBannerVisible);

        vm.HandleTodayTokensRound(42381 + 6400, T0.AddSeconds(180));
        Assert.Equal(StatusPopoverState.Active, vm.State);
        Assert.True(vm.IsBannerVisible);
    }

    [AvaloniaFact]
    public async Task Banner_attribution_survives_out_of_window_snapshot_after_reopen()
    {
        var stub = new StubQueryService
        {
            Kpi = FixtureKpi(),
            Daily = FixtureDaily(),
            Agents = FixtureAgents(),
        };
        var vm = new StatusPopoverViewModel(stub, null, new DateRangeService());
        vm.HandleTodayTokensRound(42381, T0);
        await vm.ReloadAsyncAt(T0); // 关闭前最后一次可见快照 @ T0

        // 弹层关闭 9 分钟：轮次信号照常喂入（与可见性无关），Claude Code 持续在长，最后一轮有增量
        stub.Agents =
        [
            Agent("Claude Code", 20624 + 3200 + 1200, 4.12m),
            Agent("Codex", 13582, 2.86m),
            Agent("Cursor", 5261, 1.10m),
            Agent("GitHub Copilot", 2914, 0.55m),
        ];
        vm.HandleTodayTokensRound(42381 + 3200, T0.AddMinutes(8));
        vm.HandleTodayTokensRound(42381 + 3200 + 1200, T0.AddMinutes(9));

        // 重开（OnShown 路径）：快照间隔 9 分钟超速率 45–90s 窗口。旧口径分 Agent 速率清空 →
        // 横幅落通用标题（用户报的「有时有名字有时没有」）；增量口径归属不受窗口约束，重开即指认
        // 「谁在长」。Active 来自最后一轮的真实取样，不是「上一轮取样挂账」——关闭期各轮若无增量，
        // 重开即 Idle（见 Quiet_round_clears_active_banner_and_later_growth_reactivates）。
        await vm.ReloadAsyncAt(T0.AddMinutes(9));

        Assert.Equal(StatusPopoverState.Active, vm.State);
        Assert.True(vm.IsBannerVisible);
        Assert.Contains("Claude Code", vm.BannerTitle);
    }

    [AvaloniaFact]
    public async Task Banner_attribution_on_stale_snapshot_prefers_most_recently_active_grower()
    {
        // 用户现场同款：弹层关闭期间远端 Claude Code 干了大活后早已停下，本机 ZCode 此刻才刚开工。
        // 重开首轮的快照对隔着整个关闭期，累计增量 Claude Code 压倒性大——按累计定名会把「正在
        // 工作」钉在早已停下的 Claude Code 身上，要一轮之后才校正，而用户恰恰是重开那一刻在看。
        var stub = new StubQueryService
        {
            Kpi = FixtureKpi(),
            Daily = FixtureDaily(),
            Agents = [Agent("Claude Code", 20624, 4.12m), Agent("ZCode", 1000, 0.01m)],
        };
        var vm = new StatusPopoverViewModel(stub, null, new DateRangeService());
        vm.HandleTodayTokensRound(42381, T0);
        await vm.ReloadAsyncAt(T0); // 关闭前最后一次可见快照 @ T0

        var reopenedAt = T0.AddHours(2);
        stub.Agents = [Agent("Claude Code", 20624 + 500_000_000, 4.12m), Agent("ZCode", 1000 + 300_000, 0.01m)];
        stub.Sessions =
        [
            Session("Claude Code", reopenedAt.AddMinutes(-20)), // 早已停下
            Session("ZCode", reopenedAt.AddSeconds(-10)),       // 此刻在长
        ];
        // 关闭期间轮次照常喂入；最后一轮只有 ZCode 的增量 → Active 取样
        vm.HandleTodayTokensRound(42381 + 500_000_000, reopenedAt.AddSeconds(-60));
        vm.HandleTodayTokensRound(42381 + 500_000_000 + 300_000, reopenedAt);
        await vm.ReloadAsyncAt(reopenedAt);

        Assert.Equal(StatusPopoverState.Active, vm.State);
        Assert.True(vm.IsBannerVisible);
        Assert.Contains("ZCode", vm.BannerTitle);
        Assert.DoesNotContain("Claude Code", vm.BannerTitle);
    }

    // ── Q-011: 异常不进 banner——banner 只承载实时速率；日尺度异常归位今日花费 KPI 徽标 ──

    [AvaloniaFact]
    public async Task Anomaly_shows_cost_badge_and_keeps_active_rate_banner()
    {
        var stub = new StubQueryService { Kpi = FixtureKpi(), Daily = FixtureDaily(), Agents = FixtureAgents() };
        var vm = new StatusPopoverViewModel(stub, null, new DateRangeService());
        vm.HandleTodayTokensRound(42381, T0); // 轮次基线（首轮无速率）
        await vm.ReloadAsyncAt(T0);

        // 本轮有增量 → Active banner；同轮注入异常 → 徽标与 banner 并存
        //（回归锁：D-015 旧行为 Warn 抢占 banner，触发日速率提示全天消失）
        vm.HandleTodayTokensRound(42381 + 3200, T0.AddSeconds(60));
        await vm.ReloadAsyncAt(T0.AddSeconds(60));
        vm.NoteAnomaly("今日成本是过去 7 日均值的 2.3 倍", 2.3m);

        Assert.Equal(StatusPopoverState.Active, vm.State);
        Assert.True(vm.IsBannerVisible);
        Assert.True(vm.IsCostWarn);
        Assert.Equal(string.Format(Translations.Instance.PopoverCostWarnBadgeFormat, 2.3m), vm.CostWarnBadgeText);
        Assert.Equal("今日成本是过去 7 日均值的 2.3 倍", vm.CostWarnDetail);

        // 语言切换徽标文案随 Translations 重算。生产路径 = 视图 CurrentLanguage 订阅 →
        // OnLanguageChanged → RecomputeState（视图订阅半边由 LiveText 的 TC-002 覆盖，
        // 此处 VM 级测试无视图，显式触发锁重译半边）。
        var originalLanguage = Translations.Instance.CurrentLanguage;
        try
        {
            Translations.Instance.SetLanguage(AppLanguage.English);
            vm.OnLanguageChanged();
            Assert.Equal(string.Format(Translations.Instance.PopoverCostWarnBadgeFormat, 2.3m), vm.CostWarnBadgeText);
        }
        finally
        {
            Translations.Instance.SetLanguage(originalLanguage); // 进程级单例，恢复基线
        }
    }

    [AvaloniaFact]
    public void Anomaly_without_ratio_falls_back_to_generic_badge_text()
    {
        var vm = new StatusPopoverViewModel(new StubQueryService(), null, new DateRangeService());

        vm.NoteAnomaly("未来异常种类无 Ratio 可用");

        Assert.True(vm.IsCostWarn);
        Assert.Equal(Translations.Instance.PopoverCostWarnBadge, vm.CostWarnBadgeText);
        Assert.Equal("未来异常种类无 Ratio 可用", vm.CostWarnDetail);
    }

    [AvaloniaFact]
    public void Anomaly_badge_clears_on_next_clean_round()
    {
        var vm = new StatusPopoverViewModel(new StubQueryService(), null, new DateRangeService());
        vm.NoteAnomaly("今日成本是过去 7 日均值的 2.3 倍", 2.3m);
        Assert.True(vm.IsCostWarn);

        // 下一轮无异常 → 徽标清空；本轮无增量速率 → Idle 无 banner
        vm.HandleTodayTokensRound(42381, T0.AddSeconds(60));

        Assert.False(vm.IsCostWarn);
        Assert.Equal(string.Empty, vm.CostWarnBadgeText);
        Assert.Equal(string.Empty, vm.CostWarnDetail);
        Assert.Equal(StatusPopoverState.Idle, vm.State);
        Assert.False(vm.IsBannerVisible);
    }

    [AvaloniaFact]
    public async Task Cost_warn_badge_renders_in_header_while_rate_banner_stays_active()
    {
        var stub = new StubQueryService { Kpi = FixtureKpi(), Daily = FixtureDaily(), Agents = FixtureAgents() };
        var vm = new StatusPopoverViewModel(stub, null, new DateRangeService());
        vm.HandleTodayTokensRound(42381, T0);
        await vm.ReloadAsyncAt(T0);
        vm.HandleTodayTokensRound(42381 + 3200, T0.AddSeconds(60));
        await vm.ReloadAsyncAt(T0.AddSeconds(60));
        vm.NoteAnomaly("今日成本是过去 7 日均值的 2.3 倍", 2.3m);

        var view = new StatusPopoverView { DataContext = vm };
        var window = new TestWindow { Content = view };
        window.Show();

        // 徽章渲染在头部（Q-017：品牌/状态之后的应用级警示位，不再挤占 KPI 花费格）
        var badge = Assert.Single(view.GetVisualDescendants().OfType<Border>(),
            b => b.Classes.Contains("popover-cost-warn-badge"));
        Assert.True(badge.IsVisible);
        var head = Assert.Single(view.GetVisualDescendants().OfType<Border>(),
            b => b.Classes.Contains("popover-head"));
        Assert.Contains(badge, head.GetVisualDescendants());

        // banner 仍是 Active 速率形态（warn 配色类已随 D-015 Warn 态撤除）
        var banner = Assert.Single(view.GetVisualDescendants().OfType<Border>(),
            b => b.Classes.Contains("popover-banner"));
        Assert.True(banner.IsVisible);
        Assert.DoesNotContain("warn", banner.Classes);

        // 无异常轮次 → 徽章随 IsVisible 绑定隐藏
        vm.HandleTodayTokensRound(42381 + 3200, T0.AddSeconds(120));
        Assert.False(vm.IsCostWarn);
        Assert.False(badge.IsVisible);

        window.Close();
    }

    [AvaloniaFact]
    public async Task Badge_tooltip_uses_chart_tip_tokens_and_badge_style_does_not_leak_into_tooltips()
    {
        // Q-018：用户目检——徽章 hover 提示两主题均橙字 + 反差底（暗色浅底橙字不可读）。
        // 根因有二：ToolTip 在逻辑树上是挂载目标的子节点，徽章嵌套样式
        // Border.popover-cost-warn-badge TextBlock（后代选择器）把 tooltip 内容 TextBlock
        // 一并染橙/压到 10px；底色则是 Semi 12.1 默认 ToolTip 配色（B-006 已证错配，
        // 图表侧当年绕行）。修法：徽章 tooltip 显式挂 chart-tip 令牌底 + 嵌套样式收敛为
        // 直接子级选择器。
        var stub = new StubQueryService { Kpi = FixtureKpi(), Daily = FixtureDaily(), Agents = FixtureAgents() };
        var vm = new StatusPopoverViewModel(stub, null, new DateRangeService());
        vm.HandleTodayTokensRound(42381, T0);
        await vm.ReloadAsyncAt(T0);
        vm.NoteAnomaly("今日成本是过去 7 日均值的 2.3 倍", 2.3m);

        var view = new StatusPopoverView { DataContext = vm };
        var window = new TestWindow { Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var badge = Assert.Single(view.GetVisualDescendants().OfType<Border>(),
            b => b.Classes.Contains("popover-cost-warn-badge"));
        Assert.True(badge.IsVisible);

        // 1) tooltip = 显式 ToolTip + chart-tip 类（逃离 Semi 默认配色，与图表悬浮面同源令牌）
        var tip = Assert.IsAssignableFrom<Avalonia.Controls.ToolTip>(ToolTip.GetTip(badge));
        Assert.Contains("chart-tip", tip.Classes);

        // 2) 徽章文本（自类 popover-cost-warn-text）仍染橙（样式本体不因收敛而失效）
        // 2) 徽章文本（自类 popover-cost-warn-text）仍染橙（样式本体不因收敛而失效）。
        //    橙令牌在 ThemeDictionaries（明暗各自值），须带 ThemeVariant 三参取值——
        //    单参 FindResource 不解主题字典恒 UnsetValue（Q-014「FindResource 两路径
        //    非同实例」教训的同族坑，本卡 DIAG 实测留痕）
        var badgeText = Assert.IsType<TextBlock>(badge.Child);
        Assert.Contains("popover-cost-warn-text", badgeText.Classes);
        badgeText.TryFindResource("AppAccentOrangeBrush", badgeText.ActualThemeVariant, out var orangeObj);
        var orange = Assert.IsType<SolidColorBrush>(orangeObj).Color;
        Assert.Equal(orange, Assert.IsType<SolidColorBrush>(badgeText.Foreground).Color);

        // 3) badge 类 Border 下的无类深层 TextBlock 不被染（后代选择器越界 = tooltip
        //    内容漏染的根因；有人改回嵌套后代选择器时此锁红）
        var deepHost = new StackPanel();
        var deep = new TextBlock { Text = "deep" };
        deepHost.Children.Add(deep);
        Assert.IsAssignableFrom<Panel>(badge.Parent).Children.Add(
            new Border { Classes = { "popover-cost-warn-badge" }, Child = deepHost });
        Dispatcher.UIThread.RunJobs();
        Assert.False(deep.Foreground is ISolidColorBrush b && b.Color == orange,
            "徽章样式不应作用于无类子级（ToolTip 内容漏染的根因）");

        window.Close();
    }

    [AvaloniaFact]
    public async Task Kpi_three_values_share_one_font_size_and_equal_columns()
    {
        // Q-017：KPI 主次字号层级（22/17）撤除——三格同字号（17）同列宽（*,*,*）
        var stub = new StubQueryService { Kpi = FixtureKpi(), Daily = FixtureDaily(), Agents = FixtureAgents() };
        var vm = new StatusPopoverViewModel(stub, null, new DateRangeService());
        vm.HandleTodayTokensRound(42381, T0);
        await vm.ReloadAsyncAt(T0);

        var view = new StatusPopoverView { DataContext = vm };
        var window = new TestWindow { Content = view };
        window.Show();

        var texts = view.GetVisualDescendants().OfType<TextBlock>().ToList();
        var tokens = Assert.Single(texts, t => t.Text == vm.TodayTokensText);
        var cost = Assert.Single(texts, t => t.Text == vm.TodayCostText);
        var cache = Assert.Single(texts, t => t.Text == vm.CacheShareText);

        Assert.Equal(17, tokens.FontSize);
        Assert.Equal(tokens.FontSize, cost.FontSize);
        Assert.Equal(tokens.FontSize, cache.FontSize);
        Assert.All(new[] { tokens, cost, cache }, t => Assert.Equal(FontWeight.Bold, t.FontWeight));

        // 等列宽：三值所在的 KPI 网格三列星号份额一致（1.3* 主格已随 Q-017 撤除）
        var grid = Assert.IsType<Grid>(Assert.IsType<StackPanel>(tokens.Parent).Parent);
        Assert.Equal(3, grid.ColumnDefinitions.Count);
        Assert.All(grid.ColumnDefinitions, c => Assert.True(c.Width.IsStar));
        Assert.All(grid.ColumnDefinitions, c => Assert.Equal(grid.ColumnDefinitions[0].Width.Value, c.Width.Value));

        window.Close();
    }

    [AvaloniaFact]
    public async Task Rate_degrades_outside_refresh_window()
    {
        var stub = new StubQueryService { Kpi = FixtureKpi(), Daily = FixtureDaily(), Agents = FixtureAgents() };
        var vm = new StatusPopoverViewModel(stub, null, new DateRangeService());
        vm.HandleTodayTokensRound(42381, T0);

        // 间隔 30s（< 45s 下限：不是两个连续轮次，防启动缓存热载误判）
        vm.HandleTodayTokensRound(42381 + 3200, T0.AddSeconds(30));
        Assert.Equal(StatusPopoverState.Idle, vm.State);
        Assert.False(vm.IsBannerVisible);

        // 间隔 91s（> 90s 上限：卡定「刷新间隔 >1 分钟降级」；上一轮回写在 T0+30s）
        vm.HandleTodayTokensRound(42381 + 6400, T0.AddSeconds(121));
        Assert.Equal(StatusPopoverState.Idle, vm.State);
        Assert.False(vm.IsBannerVisible);
    }

    [AvaloniaFact]
    public async Task Empty_store_shows_honest_no_data_state()
    {
        var stub = new StubQueryService();
        var vm = new StatusPopoverViewModel(stub, null, new DateRangeService());

        await vm.ReloadAsync();

        Assert.True(vm.IsNoData);
        Assert.False(vm.HasTopAgents);
        Assert.Equal("—", vm.TodayTokensText);
        Assert.Equal("—", vm.TodayCostText);
        Assert.All(vm.SegmentShares, share => Assert.Equal(0, share));
    }

    // ── D-019: 模型用量区（Top3 按已知成本降序，未知成本沉底，无数据整块隐藏）──

    [AvaloniaFact]
    public async Task Reload_ranks_top_models_by_known_cost_and_sinks_unknown()
    {
        var stub = new StubQueryService
        {
            Kpi = FixtureKpi(),
            Daily = FixtureDaily(),
            Agents = FixtureAgents(),
            Models =
            [
                Model("claude-opus-4-5", new AggregatedCost(3.20m, false), 0.20m, 12000),
                Model("glm-5.3-flash", new AggregatedCost(12.46m, false), 0.80m, 20000),
                Model("unknown-priced", new AggregatedCost(null, true), null, 30000),
                Model("zcode-custom", new AggregatedCost(0m, false), 0m, 8000),
            ],
        };
        var vm = new StatusPopoverViewModel(stub, null, new DateRangeService());
        await vm.ReloadAsync();

        // Top3 截断：已知成本降序 glm(12.46) → claude(3.20) → zcode(已知为零)；
        // unknown-priced tokens 最多但成本未知（-1 哨兵）沉底被截断——排序看钱不看 token
        Assert.Equal(3, vm.TopModels!.Count);
        Assert.Equal(
            new[] { "glm-5.3-flash", "claude-opus-4-5", "zcode-custom" },
            vm.TopModels.Select(m => m.Name).ToArray());

        // 右列「紧凑 tokens / 价格」与实现同源组合（修正项 3，与 Agent 行统一格式）；
        // mini bar = CostShare × 100
        Assert.Equal(
            TrendChart.FormatCompactTokens(20000) + " / " + OverviewViewModel.FormatCost(new AggregatedCost(12.46m, false)),
            vm.TopModels[0].TokensCostText);
        Assert.Equal(80d, vm.TopModels[0].BarValue, 6);
        // 已知为零 ≠ 未知：zcode 行价格 $0.00 诚实显示、bar 空轨道（占比 0），不冒充"—"
        Assert.Equal(
            TrendChart.FormatCompactTokens(8000) + " / " + OverviewViewModel.FormatCost(new AggregatedCost(0m, false)),
            vm.TopModels[2].TokensCostText);
        Assert.Equal(0d, vm.TopModels[2].BarValue, 6);
    }

    [AvaloniaFact]
    public async Task Model_section_renders_three_rows_and_hides_when_empty()
    {
        var stub = new StubQueryService
        {
            Kpi = FixtureKpi(),
            Daily = FixtureDaily(),
            Agents = FixtureAgents(),
            Models =
            [
                Model("claude-opus-4-5", new AggregatedCost(3.20m, false), 0.20m, 12000),
                Model("glm-5.3-flash", new AggregatedCost(12.46m, false), 0.80m, 20000),
                Model("zcode-custom", new AggregatedCost(0m, false), 0m, 8000),
            ],
        };
        var vm = new StatusPopoverViewModel(stub, null, new DateRangeService());
        await vm.ReloadAsync();
        var view = new StatusPopoverView { DataContext = vm };
        var window = new TestWindow { Content = view };
        window.Show();

        var section = view.FindControl<StackPanel>("TopModelsSection");
        Assert.NotNull(section);
        Assert.True(section.IsVisible);
        Assert.Equal(3, view.GetVisualDescendants().OfType<Border>()
            .Count(b => b.Classes.Contains("model-chip-lg")));

        // 清空模型数据 → 重查 → 区块整体隐藏（Agent 区已有诚实空态，不渲染第二处）
        stub.Models = Array.Empty<DimensionUsageRow>();
        await vm.ReloadAsync();
        Assert.False(vm.HasTopModels);
        Assert.False(section.IsVisible);
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<Border>(),
            b => b.Classes.Contains("model-chip-lg"));

        window.Close();
    }

    [Fact]
    public void Model_row_command_navigates_to_models_page()
    {
        PageId? navigated = null;
        var vm = new StatusPopoverViewModel(null, null, null, pageId => navigated = pageId);

        vm.OpenModelsCommand!.Execute(null);

        Assert.Equal(PageId.Models, navigated);
    }

    // ── 布局回归：行钮/footer 按钮须撑满对齐（Semi Button 主题默认 HorizontalAlignment=Center，
    //    收缩到内容自然宽度后整行居中，左右两列逐行漂移——见 2026-10-19 Top agents 对齐修复）──

    [AvaloniaFact]
    public async Task Top_agent_rows_stretch_and_align_both_edges()
    {
        var stub = new StubQueryService { Kpi = FixtureKpi(), Daily = FixtureDaily(), Agents = FixtureAgents() };
        var vm = new StatusPopoverViewModel(stub, null, new DateRangeService());
        await vm.ReloadAsync();

        var view = new StatusPopoverView { DataContext = vm };
        var window = new TestWindow { Content = view };
        window.Show(); // 触发首局布局

        var rows = view.GetVisualDescendants().OfType<Button>()
            .Where(b => b.Classes.Contains("popover-agent-row")).ToList();
        Assert.Equal(4, rows.Count);

        // 行按钮等宽撑满（fixture 四行 token 量级不同 → 自然宽度本就不同，等宽即证明 stretch）
        Assert.All(rows, r => Assert.True(
            Math.Abs(r.Bounds.Width - rows[0].Bounds.Width) < 0.5,
            $"行按钮宽度不一致（应撑满）: {string.Join(", ", rows.Select(x => x.Bounds.Width))}"));

        // 行内元素 Bounds 相对各自父级，先折算到行按钮坐标系再跨行比较
        static double OffsetWithin(Avalonia.Visual node, Avalonia.Visual row)
        {
            var offset = 0d;
            for (var cur = node.Parent as Avalonia.Visual; cur is not null && cur != row; cur = cur.Parent as Avalonia.Visual)
                offset += cur.Bounds.Left;
            return offset;
        }

        // 图标芯片左缘逐行对齐
        var chipLefts = rows.Select(r =>
            {
                var chip = r.GetVisualDescendants().OfType<Border>()
                    .First(b => b.Classes.Contains("agent-chip-lg"));
                return chip.Bounds.Left + OffsetWithin(chip, r);
            })
            .ToList();
        Assert.All(chipLefts, c => Assert.True(
            Math.Abs(c - chipLefts[0]) < 0.5,
            $"行图标左缘未对齐: {string.Join(", ", chipLefts)}"));

        // 右列数字右缘逐行对齐
        var tokenRights = rows.Zip(vm.TopAgents!, (r, row) => (Row: r, Text: row.TokensCostText))
            .Select(x =>
            {
                var text = x.Row.GetVisualDescendants().OfType<TextBlock>()
                    .First(t => t.Text == x.Text);
                return text.Bounds.Right + OffsetWithin(text, x.Row);
            })
            .ToList();
        Assert.All(tokenRights, t => Assert.True(
            Math.Abs(t - tokenRights[0]) < 0.5,
            $"右列数字右缘未对齐: {string.Join(", ", tokenRights)}"));

        window.Close();
    }

    [AvaloniaFact]
    public async Task Footer_buttons_fill_their_grid_columns()
    {
        var stub = new StubQueryService { Kpi = FixtureKpi(), Daily = FixtureDaily(), Agents = FixtureAgents() };
        var vm = new StatusPopoverViewModel(stub, null, new DateRangeService());
        await vm.ReloadAsync();

        var view = new StatusPopoverView { DataContext = vm };
        var window = new TestWindow { Content = view };
        window.Show();

        var footer = view.GetVisualDescendants().OfType<Button>()
            .Where(b => b.Classes.Contains("popover-btn")).ToList();
        Assert.Equal(2, footer.Count);

        var grid = Assert.IsType<Grid>(footer[0].Parent);
        // 两枚按钮分别贴齐所在列外缘（列宽 *,1.4*），而非收缩后居中（Bounds 均相对同一 Grid）
        Assert.True(Math.Abs(footer[0].Bounds.Left) < 0.5,
            $"footer 次按钮未贴列左缘: {footer[0].Bounds.Left}");
        Assert.True(Math.Abs(footer[1].Bounds.Right - grid.Bounds.Width) < 0.5,
            $"footer 主按钮未贴列右缘: {footer[1].Bounds.Right} vs {grid.Bounds.Width}");

        window.Close();
    }

    // ── TC-002: 切语言重译 ──

    [AvaloniaFact]
    public void Language_switch_retranslates_live_text_via_view_subscription()
    {
        var vm = new StatusPopoverViewModel(null, null, null);
        var view = new StatusPopoverView { DataContext = vm };
        var window = new TestWindow { Content = view };
        window.Show(); // 挂树订阅 CurrentLanguage（B-007 挂树/脱树对称）

        var live = view.FindControl<TextBlock>("LiveTextBlock");
        Assert.NotNull(live);
        var originalLanguage = Translations.Instance.CurrentLanguage;
        try
        {
            Assert.Equal(Translations.Instance.PopoverLiveIdle, live!.Text);

            Translations.Instance.SetLanguage(AppLanguage.English);
            // 语言无关断言：两侧随语言同步重解析（视图订阅 → VM OnLanguageChanged → LiveText 重取串）
            Assert.Equal(Translations.Instance.PopoverLiveIdle, live.Text);
            Assert.Equal(vm.LiveText, live.Text);

            Translations.Instance.SetLanguage(originalLanguage);
            Assert.Equal(Translations.Instance.PopoverLiveIdle, live.Text);
        }
        finally
        {
            Translations.Instance.SetLanguage(originalLanguage); // 进程级单例，恢复基线
        }

        window.Close();
    }

    // ── 令牌纪律：视图零硬编码色值（剔除 XML 注释后扫描 hex 字面量）──

    [Fact]
    public void StatusPopoverView_axaml_has_no_hardcoded_colors()
    {
        var axaml = File.ReadAllText(
            FindSourceFile("src/Tokenmetry.App/Views/StatusPopoverView.axaml"));
        var withoutComments = Regex.Replace(axaml, "<!--.*?-->", string.Empty, RegexOptions.Singleline);
        var hexColors = Regex.Matches(withoutComments, "#[0-9a-fA-F]{3,8}\\b");
        Assert.True(hexColors.Count == 0,
            "StatusPopoverView.axaml 存在硬编码色值（设计令牌纪律：一律 DynamicResource）：" +
            string.Join(", ", hexColors.Select(m => m.Value)));
    }

    // ── 轮次信号接线（真实 DashboardViewModel 刷新线 + 临时 facts 库）：Active → Idle 的唯一出口 ──

    [AvaloniaFact]
    public async Task Refresh_round_with_unchanged_today_tokens_returns_active_banner_to_idle()
    {
        // 用户现场：Claude Code 停了快 20 分钟，弹层仍挂「Claude Code 正在工作」。根因 = 速率机搭
        // TodayTokens 的 PropertyChanged——总量不变就不触发，最后一拍 Active 取样永久挂账。
        // 回归锁走真实刷新线：今日总量与上一轮相同的轮次终态后必须回 Idle（旧实现下本用例必挂）。
        await AssertNextRefreshRoundEndsActiveBannerAsync(
            new StaticUsageDataSource([new DailyUsageSummary { Date = "2026-11-02", TotalTokens = 45_581 }]),
            expectedStatus: "ok");
    }

    [AvaloniaFact]
    public async Task No_data_refresh_round_returns_active_banner_to_idle()
    {
        // 零数据轮没有新总量（dashboard 仍是上一轮的值）：同样按「本轮无增量」收起横幅
        await AssertNextRefreshRoundEndsActiveBannerAsync(new StaticUsageDataSource([]), expectedStatus: "no data");
    }

    [AvaloniaFact]
    public async Task Failed_refresh_round_returns_active_banner_to_idle()
    {
        // 扫描持续失败期间不能让上一轮的「正在工作」挂死
        await AssertNextRefreshRoundEndsActiveBannerAsync(new ThrowingUsageDataSource(), expectedStatus: "error");
    }

    /// <summary>真实刷新线跑「首轮 → 注入一拍 Active → 再跑一轮」，断言第二轮回 Idle 且 dashboard
    /// 终态符合预期。首轮让 dashboard.TodayTokens 先落到位——旧实现靠它的值变化喂速率机，第二轮
    /// 值不变就没有下一拍，Active 挂死。</summary>
    private static async Task AssertNextRefreshRoundEndsActiveBannerAsync(IUsageDataSource source, string expectedStatus)
    {
        var dbPath = NewTempDbPath();
        try
        {
            var dashboard = CreateRefreshLineDashboard(source, dbPath);
            var vm = new StatusPopoverViewModel(new StubQueryService(), dashboard, new DateRangeService());

            await dashboard.RefreshAsync();
            Dispatcher.UIThread.RunJobs();

            // 注入一拍 Active（60s 前的基线 → 本轮 +3200）
            vm.HandleTodayTokensRound(42_381, DateTimeOffset.Now.AddSeconds(-60));
            vm.HandleTodayTokensRound(45_581, DateTimeOffset.Now);
            Assert.Equal(StatusPopoverState.Active, vm.State);
            Assert.True(vm.IsBannerVisible);

            await dashboard.RefreshAsync();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(expectedStatus, dashboard.Status);
            Assert.Equal(StatusPopoverState.Idle, vm.State);
            Assert.False(vm.IsBannerVisible);
        }
        finally
        {
            DeleteTempDb(dbPath);
        }
    }

    [AvaloniaFact]
    public async Task Same_round_anomaly_survives_round_signal_and_keeps_rate_banner()
    {
        // 轮次信号先于同轮异常（DashboardViewModel 契约）在弹层侧的效果：轮次处清上一轮徽标，同轮
        // 异常随后置回 → banner 与徽标并存。顺序反了徽标会被清掉。
        var dbPath = NewTempDbPath();
        try
        {
            // spike 夹具行（今日 10 / 历史 1、1 → 倍率 2.5）
            var dashboard = CreateRefreshLineDashboard(
                new StaticUsageDataSource(
                [
                    new DailyUsageSummary { Date = "2026-11-02", TotalTokens = 45_581, TotalCostUsd = 10m },
                    new DailyUsageSummary { Date = "2026-11-01", TotalCostUsd = 1m },
                    new DailyUsageSummary { Date = "2026-10-31", TotalCostUsd = 1m },
                ]),
                dbPath);
            var vm = new StatusPopoverViewModel(new StubQueryService(), dashboard, new DateRangeService());

            // 上一轮基线（60s 前）→ 本轮 +3200 → 速率成立
            vm.HandleTodayTokensRound(42_381, DateTimeOffset.Now.AddSeconds(-60));
            await dashboard.RefreshAsync();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(StatusPopoverState.Active, vm.State);
            Assert.True(vm.IsBannerVisible);
            Assert.True(vm.IsCostWarn);
        }
        finally
        {
            DeleteTempDb(dbPath);
        }
    }

    /// <summary>真实刷新线的 dashboard 装配：mock 源（PersistsFacts=false → 轮内真实走 CacheService
    /// 落库）+ 临时 facts 库，同 ManualRefreshTests。</summary>
    private static DashboardViewModel CreateRefreshLineDashboard(IUsageDataSource source, string dbPath)
    {
        var today = new FixedTodayDateRangeService();
        return new DashboardViewModel(
            new DashboardService(today),
            new CacheService(new SqliteUsageStore(dbPath)),
            source,
            new AnomalyDetector(),
            today,
            new AppSettings());
    }

    private static string NewTempDbPath() =>
        Path.Combine(Path.GetTempPath(), $"tokenmetry-popover-round-{Guid.NewGuid():N}.db");

    private static void DeleteTempDb(string dbPath)
    {
        // A-1（Windows）：清连接池再删临时库，POSIX 上无副作用
        SqliteConnection.ClearAllPools();
        if (File.Exists(dbPath))
        {
            File.Delete(dbPath);
        }
    }

    private sealed class FixedTodayDateRangeService : DateRangeService
    {
        public override string Today() => "2026-11-02";
    }

    private sealed class StaticUsageDataSource(List<DailyUsageSummary> rows) : IUsageDataSource
    {
        public Task<List<DailyUsageSummary>> GetDailyUsageAsync(CancellationToken ct = default) => Task.FromResult(rows);
    }

    private sealed class ThrowingUsageDataSource : IUsageDataSource
    {
        public Task<List<DailyUsageSummary>> GetDailyUsageAsync(CancellationToken ct = default) =>
            throw new InvalidOperationException("scan failed");
    }

    // ── 速率跟踪器与分 Agent 差值（纯逻辑对账）──

    [Fact]
    public void RefreshRateTracker_first_round_sets_baseline_only()
    {
        var tracker = new RefreshRateTracker();
        var first = tracker.Feed(42381, T0);
        Assert.Null(first.TokensPerMinute);

        var second = tracker.Feed(42381 + 3200, T0.AddSeconds(60));
        Assert.Equal(3200, second.TokensPerMinute!.Value, 6);
        Assert.Equal(T0.AddSeconds(60), second.LastIncrementAt);
    }

    [Fact]
    public void RefreshRateTracker_rebases_on_decrease_without_rate()
    {
        var tracker = new RefreshRateTracker();
        tracker.Feed(42381, T0);
        // 跨日回落：负增量只重定基线
        var sample = tracker.Feed(500, T0.AddSeconds(60));
        Assert.Null(sample.TokensPerMinute);
        // 回落后再增量照常出速率
        var next = tracker.Feed(3700, T0.AddSeconds(120));
        Assert.Equal(3200, next.TokensPerMinute!.Value, 6);
    }

    [Fact]
    public void ComputeAgentRates_pairs_snapshots_within_window_only()
    {
        var prev = new Dictionary<string, long> { ["Claude Code"] = 20624, ["Codex"] = 13582 };
        var curr = new Dictionary<string, long> { ["Claude Code"] = 23824, ["Codex"] = 13000, ["New Agent"] = 4000 };

        var rates = StatusPopoverViewModel.ComputeAgentRates(prev, T0, curr, T0.AddSeconds(60));

        Assert.Equal(3200, rates["Claude Code"], 6);      // 增量 → 速率
        Assert.False(rates.ContainsKey("Codex"));          // 回落 → 无速率（不伪造）
        Assert.False(rates.ContainsKey("New Agent"));      // 首次出现 → 无同源基线
    }

    [Fact]
    public void ComputeAgentRates_ignores_out_of_window_interval()
    {
        var prev = new Dictionary<string, long> { ["Claude Code"] = 20624 };
        var rates = StatusPopoverViewModel.ComputeAgentRates(
            prev, T0, new Dictionary<string, long> { ["Claude Code"] = 23824 }, T0.AddSeconds(120));
        Assert.Empty(rates);
    }

    [Fact]
    public void ComputeAgentDeltas_counts_first_seen_as_full_gain()
    {
        var prev = new Dictionary<string, long> { ["Claude Code"] = 20624, ["Codex"] = 13582 };
        var curr = new Dictionary<string, long> { ["Claude Code"] = 23824, ["Codex"] = 13000, ["New Agent"] = 4000 };

        var deltas = StatusPopoverViewModel.ComputeAgentDeltas(prev, curr);

        Assert.Equal(3200, deltas["Claude Code"]);   // 增量
        Assert.False(deltas.ContainsKey("Codex"));   // 回落 → 不产出
        Assert.Equal(4000, deltas["New Agent"]);     // 首次出现 → 现值全量计（上次缺席 = 今日零记录）
    }

    // ── 横幅归属定名（ResolveBannerAgent 纯逻辑对账）──

    [Fact]
    public void ResolveBannerAgent_fresh_pair_takes_largest_delta()
    {
        // 相邻两轮的配对：增量就是这一轮的长势，最近活动不参与定名
        var deltas = new Dictionary<string, long> { ["Claude Code"] = 500_000_000, ["ZCode"] = 300_000 };
        var lastActive = new Dictionary<string, DateTimeOffset>
        {
            ["Claude Code"] = T0,
            ["ZCode"] = T0.AddMinutes(10),
        };

        Assert.Equal(
            "Claude Code",
            StatusPopoverViewModel.ResolveBannerAgent(deltas, previousSnapshotIsFresh: true, lastActive));
    }

    [Fact]
    public void ResolveBannerAgent_stale_pair_prefers_most_recently_active_candidate()
    {
        // 快照对陈旧：增量是整个关闭期的累计，最大者早已停下 → 候选里最近活动的定名。
        // 没进候选的 Agent（无正增量）活动再新也不认。
        var deltas = new Dictionary<string, long>
        {
            ["Claude Code"] = 500_000_000,
            ["Codex"] = 900_000,
            ["ZCode"] = 300_000,
        };
        var lastActive = new Dictionary<string, DateTimeOffset>
        {
            ["Claude Code"] = T0,
            ["Codex"] = T0.AddMinutes(5),
            ["ZCode"] = T0.AddMinutes(10),
            ["Cursor"] = T0.AddMinutes(20),
        };

        Assert.Equal(
            "ZCode",
            StatusPopoverViewModel.ResolveBannerAgent(deltas, previousSnapshotIsFresh: false, lastActive));
    }

    [Fact]
    public void ResolveBannerAgent_stale_pair_keeps_largest_delta_when_it_has_no_session_data()
    {
        // 最大增量者没有会话数据（纯 facts 源）→ 无从证伪，维持原判
        var deltas = new Dictionary<string, long> { ["Claude Code"] = 500_000_000, ["ZCode"] = 300_000 };
        var lastActive = new Dictionary<string, DateTimeOffset> { ["ZCode"] = T0.AddMinutes(10) };

        Assert.Equal(
            "Claude Code",
            StatusPopoverViewModel.ResolveBannerAgent(deltas, previousSnapshotIsFresh: false, lastActive));
    }

    [Fact]
    public void ResolveBannerAgent_without_candidates_yields_null_for_generic_title()
    {
        Assert.Null(StatusPopoverViewModel.ResolveBannerAgent(
            new Dictionary<string, long>(),
            previousSnapshotIsFresh: true,
            new Dictionary<string, DateTimeOffset>()));
    }

    private static SessionListRow Session(string agent, DateTimeOffset lastSeen) => new()
    {
        SessionId = "s-" + agent,
        Agent = agent,
        LastSeenAt = lastSeen,
        TotalTokens = 1000,
    };

    private static string FindSourceFile(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, relativePath)))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, relativePath);
    }
}
