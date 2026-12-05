using Tokenmetry.App.ViewModels;
using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Services;

namespace Tokenmetry.App.Tests.ViewModels;

public class DashboardViewModelTests
{
    [Fact]
    public async Task RefreshAsync_HidesDebugInfo_WhenDisabledInSettings()
    {
        var viewModel = CreateDashboardViewModel(
            new AppSettings { ShowDebugInfo = false },
            new FixedDateRangeService("2026-06-19"),
            new[] { new DailyUsageSummary { Date = "2026-06-19", TotalCostUsd = 1m } });

        await viewModel.RefreshAsync();

        viewModel.DebugInfo.Should().NotBeEmpty();
        viewModel.IsDebugInfoVisible.Should().BeFalse();
    }

    [Fact]
    public async Task RefreshAsync_ShowsDebugInfo_WhenEnabledInSettings()
    {
        var viewModel = CreateDashboardViewModel(
            new AppSettings { ShowDebugInfo = true },
            new FixedDateRangeService("2026-06-19"),
            new[] { new DailyUsageSummary { Date = "2026-06-19", TotalCostUsd = 1m } });

        await viewModel.RefreshAsync();

        viewModel.DebugInfo.Should().NotBeEmpty();
        viewModel.IsDebugInfoVisible.Should().BeTrue();
    }

    // spike 夹具行（今日 10 / 历史 1、1 → 均值 4、倍率 2.5）供异常事件用例共享
    private static List<DailyUsageSummary> SpikeRows() => new()
    {
        new DailyUsageSummary { Date = "2026-06-19", TotalCostUsd = 10m },
        new DailyUsageSummary { Date = "2026-06-18", TotalCostUsd = 1m },
        new DailyUsageSummary { Date = "2026-06-17", TotalCostUsd = 1m },
    };

    // ---- 异常检测（Q-016：in-app toast 通知通道删除，AnomalyDetected 事件是异常唯一出口）----

    [Fact]
    public async Task RefreshAsync_AnomalyDetected_CarriesFormattedMessageAndRatio()
    {
        // 载荷契约：文案走 FormatAnomalyMessage（按 Kind 取串、语言随 UI）+ 检测器原始倍率
        //（弹层今日花费 KPI 徽标 ↑{ratio}× 均值 文案依赖）。断言与共享格式化器输出比对，语言无关。
        DashboardViewModel.AnomalyRaised? raised = null;
        var viewModel = CreateDashboardViewModel(
            new FakeUsageStore(),
            new FakeUsageDataSource(SpikeRows()),
            new AppSettings(),
            new FixedDateRangeService("2026-06-19"));
        viewModel.AnomalyDetected += (_, a) => raised = a;

        await viewModel.RefreshAsync();

        raised.Should().NotBeNull();
        raised!.Ratio.Should().Be(2.5m);
        raised.Message.Should().Be(DashboardViewModel.FormatAnomalyMessage(
            new AnomalyNotice { Kind = "daily_cost_spike", Ratio = 2.5m }, 3));
    }

    [Fact]
    public async Task RefreshAsync_AnomalyDetected_RaisedEveryRound_WhileAnomalyHolds()
    {
        // 弹层徽标契约（Q-011）：徽标靠"异常轮次每轮置回、无异常轮次清空"维持——
        // 日累计异常全天为真，事件必须每轮照发（检测持续存在）。
        var raised = 0;
        var viewModel = CreateDashboardViewModel(
            new FakeUsageStore(),
            new FakeUsageDataSource(SpikeRows()),
            new AppSettings(),
            new FixedDateRangeService("2026-06-19"));
        viewModel.AnomalyDetected += (_, _) => raised++;

        await viewModel.RefreshAsync();
        await viewModel.RefreshAsync();
        await viewModel.RefreshAsync();

        raised.Should().Be(3);
    }

    [Fact]
    public async Task RefreshAsync_NoAnomalyRaised_WhenCostIsNormal()
    {
        // 正常态（倍率未达阈值）不 raise——弹层徽标清除路径的前提。
        var raised = 0;
        var viewModel = CreateDashboardViewModel(
            new FakeUsageStore(),
            new FakeUsageDataSource(new List<DailyUsageSummary>
            {
                new() { Date = "2026-06-19", TotalCostUsd = 1m },
                new() { Date = "2026-06-18", TotalCostUsd = 1m },
                new() { Date = "2026-06-17", TotalCostUsd = 1m },
            }),
            new AppSettings(),
            new FixedDateRangeService("2026-06-19"));
        viewModel.AnomalyDetected += (_, _) => raised++;

        await viewModel.RefreshAsync();

        raised.Should().Be(0);
    }

    // ---- 轮次终态信号（弹层「正在工作」横幅的轮次信号；不能拿 TodayTokens 值变化顶替）----

    [Fact]
    public async Task RefreshAsync_RaisesRefreshRoundCompleted_EveryRound_EvenWhenTodayTokensUnchanged()
    {
        // 静态数据源连刷三轮：TodayTokens 的 PropertyChanged 只在首轮响一次（值不变不触发），轮次
        // 信号必须三轮各一次。上一版弹层速率机拿值变化当轮次信号——今日总量一停（没有 Agent 在
        // 干活）就再没有下一拍，最后一拍 Active 取样永久挂账，「X 正在工作」横幅停不下来。
        var rounds = 0;
        var todayTokensChanges = 0;
        var viewModel = CreateDashboardViewModel(
            new FakeUsageStore(),
            new FakeUsageDataSource(new List<DailyUsageSummary> { new() { Date = "2026-06-19", TotalTokens = 1000 } }),
            new AppSettings(),
            new FixedDateRangeService("2026-06-19"));
        viewModel.RefreshRoundCompleted += (_, _) => rounds++;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DashboardViewModel.TodayTokens))
            {
                todayTokensChanges++;
            }
        };

        await viewModel.RefreshAsync();
        await viewModel.RefreshAsync();
        await viewModel.RefreshAsync();

        todayTokensChanges.Should().Be(1, "值变化信号不是轮次信号");
        rounds.Should().Be(3);
    }

    [Fact]
    public async Task RefreshAsync_RaisesRefreshRoundCompleted_OnNoDataAndErrorRounds()
    {
        // 零数据 / 失败轮同样发：弹层据此把上一轮 Active 取样按「本轮无增量」翻回 Idle，
        // 不让「正在工作」在扫描失败期间挂死。
        var rounds = 0;
        var today = new FixedDateRangeService("2026-06-19");

        var empty = CreateDashboardViewModel(
            new FakeUsageStore(),
            new FakeUsageDataSource(new List<DailyUsageSummary>()),
            new AppSettings(),
            today);
        empty.RefreshRoundCompleted += (_, _) => rounds++;
        await empty.RefreshAsync();
        empty.Status.Should().Be("no data");

        var failing = CreateDashboardViewModel(
            new FakeUsageStore(),
            new FakeUsageDataSource(new List<DailyUsageSummary>(), throws: true),
            new AppSettings(),
            today);
        failing.RefreshRoundCompleted += (_, _) => rounds++;
        await failing.RefreshAsync();
        failing.Status.Should().Be("error");

        rounds.Should().Be(2);
    }

    [Fact]
    public async Task RefreshAsync_SignalsRoundBeforeSameRoundAnomalies()
    {
        // 顺序契约：弹层在轮次信号处清上一轮异常徽标，本轮异常随后置回——信号若晚于同轮异常，
        // 徽标会被清掉（徽标靠「异常轮次每轮置回」维持，见上）。
        var order = new List<string>();
        var viewModel = CreateDashboardViewModel(
            new FakeUsageStore(),
            new FakeUsageDataSource(SpikeRows()),
            new AppSettings(),
            new FixedDateRangeService("2026-06-19"));
        viewModel.RefreshRoundCompleted += (_, _) => order.Add("round");
        viewModel.AnomalyDetected += (_, _) => order.Add("anomaly");

        await viewModel.RefreshAsync();

        order.Should().Equal("round", "anomaly");
    }

    [Fact]
    public void Constructor_WarmsCacheOnly_DoesNotTriggerRefresh()
    {
        // 首轮采集刷新由 App 启动路径 BeginStartupDataRefreshAsync 唯一持有；构造时机只热缓存，
        // 不自触发扫描（旧版在 UI 线程上内联整条采集管道，冻结首启窗口）。
        var dataSource = new FakeUsageDataSource(new List<DailyUsageSummary>());

        _ = CreateDashboardViewModel(
            new FakeUsageStore(),
            dataSource,
            new AppSettings(),
            new FixedDateRangeService("2026-06-19"));

        dataSource.CallCount.Should().Be(0);
    }

    [Fact]
    public void ShouldShowHistoricalOnlyHintFor_ReturnsTrue_WhenOnlyHistoricalDataExists()
    {
        var summary = new DashboardSummary
        {
            TodayCostUsd = 0,
            WeekCostUsd = 0,
            MonthCostUsd = 0,
            TodayTokens = 0,
            LatestDataDate = "2026-01-03",
            LatestDayCostUsd = 2.5m,
            LatestDayTokens = 250,
            AllTimeCostUsd = 4.0m,
            AllTimeTokens = 400
        };

        DashboardViewModel.ShouldShowHistoricalOnlyHintFor(summary).Should().BeTrue();
    }

    [Fact]
    public void ShouldShowHistoricalOnlyHintFor_ReturnsFalse_WhenCurrentPeriodDataExists()
    {
        var summary = new DashboardSummary
        {
            TodayCostUsd = 1.25m,
            WeekCostUsd = 1.25m,
            MonthCostUsd = 1.25m,
            TodayTokens = 125,
            LatestDataDate = "2026-01-10",
            LatestDayCostUsd = 1.25m,
            LatestDayTokens = 125,
            AllTimeCostUsd = 10.0m,
            AllTimeTokens = 1000
        };

        DashboardViewModel.ShouldShowHistoricalOnlyHintFor(summary).Should().BeFalse();
    }

    [Fact]
    public async Task RefreshAsync_ExposesTodayCacheReadShare_FromSummary()
    {
        // 托盘 tooltip 摘要行的数据出口：BuildDashboard 的今日命中率透传为 VM 属性
        var viewModel = CreateDashboardViewModel(
            new AppSettings(),
            new FixedDateRangeService("2026-06-19"),
            new[]
            {
                new DailyUsageSummary
                {
                    Date = "2026-06-19",
                    TotalTokens = 1000,
                    CacheReadTokens = 983,
                    TotalCostUsd = 8.8m
                }
            });

        await viewModel.RefreshAsync();

        viewModel.TodayCacheReadShare.Should().Be(0.983m);
    }

    [Fact]
    public async Task RefreshAsync_SavesCache_WhenDataSourceDoesNotPersistFacts()
    {
        var store = new FakeUsageStore();
        var viewModel = CreateDashboardViewModel(
            store,
            new FakeUsageDataSource(new List<DailyUsageSummary> { new() { Date = "2026-06-19", TotalCostUsd = 1m } }),
            new AppSettings(),
            new FixedDateRangeService("2026-06-19"));

        await viewModel.RefreshAsync();

        store.ReplaceCalls.Should().Be(1);
    }

    [Fact]
    public async Task RefreshAsync_SkipsCacheSave_WhenDataSourcePersistsFacts()
    {
        // I-005：本地采集源已在数据源内部写 facts 并读回，重复落库会把 full 行有损重分解。
        var store = new FakeUsageStore();
        var viewModel = CreateDashboardViewModel(
            store,
            new FakeUsageDataSource(new List<DailyUsageSummary> { new() { Date = "2026-06-19", TotalCostUsd = 1m } }, persistsFacts: true),
            new AppSettings(),
            new FixedDateRangeService("2026-06-19"));

        await viewModel.RefreshAsync();

        store.ReplaceCalls.Should().Be(0);
        viewModel.HasData.Should().BeTrue();
    }

    private static DashboardViewModel CreateDashboardViewModel(
        AppSettings settings,
        DateRangeService dateRangeService,
        IEnumerable<DailyUsageSummary> rows)
    {
        return CreateDashboardViewModel(
            new FakeUsageStore(), new FakeUsageDataSource(rows.ToList()), settings, dateRangeService);
    }

    private static DashboardViewModel CreateDashboardViewModel(
        FakeUsageStore store,
        FakeUsageDataSource dataSource,
        AppSettings settings,
        DateRangeService dateRangeService)
    {
        return new DashboardViewModel(
            new DashboardService(dateRangeService),
            new CacheService(store),
            dataSource,
            new AnomalyDetector(),
            dateRangeService,
            settings);
    }

    private sealed class FixedDateRangeService : DateRangeService
    {
        private readonly string _today;

        public FixedDateRangeService(string today)
        {
            _today = today;
        }

        public override string Today() => _today;
    }

    private sealed class FakeUsageDataSource : IUsageDataSource
    {
        private readonly List<DailyUsageSummary> _rows;
        private readonly bool _persistsFacts;
        private readonly bool _throws;

        public FakeUsageDataSource(List<DailyUsageSummary> rows, bool persistsFacts = false, bool throws = false)
        {
            _rows = rows;
            _persistsFacts = persistsFacts;
            _throws = throws;
        }

        public bool PersistsFacts => _persistsFacts;

        public int CallCount { get; private set; }

        public Task<List<DailyUsageSummary>> GetDailyUsageAsync(CancellationToken ct = default)
        {
            CallCount++;
            return _throws
                ? throw new InvalidOperationException("scan failed")
                : Task.FromResult(_rows);
        }
    }

    private sealed class FakeUsageStore : IUsageStore
    {
        private readonly List<UsageFact> _facts = new();

        public FakeUsageStore(params DailyUsageSummary[] seededRows)
        {
            _facts.AddRange(UsageFactsMapper.FromDailySummaries(seededRows));
        }

        public int ReplaceCalls { get; private set; }

        public Task<string> GetLocalDeviceIdAsync(CancellationToken ct = default) => Task.FromResult(string.Empty);

        public Task<string> GetLocalDeviceNameAsync(CancellationToken ct = default) => Task.FromResult(string.Empty);
        public Task SetLocalDeviceNameAsync(string name, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpsertRemoteUsageFactsAsync(IReadOnlyList<UsageFact> facts, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpsertRemoteSessionFactsAsync(IReadOnlyList<SessionFact> facts, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<UsageFact>> GetLocalUsageFactsSinceAsync(DateTimeOffset since, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<UsageFact>>(Array.Empty<UsageFact>());
        public Task<IReadOnlyList<SessionFact>> GetLocalSessionFactsSinceAsync(DateTimeOffset since, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SessionFact>>(Array.Empty<SessionFact>());
        public Task<(DateTimeOffset? LastPushedAt, long LastPullSeq)> GetSyncCursorAsync(CancellationToken ct = default) => Task.FromResult<(DateTimeOffset?, long)>((null, 0L));
        public Task SetSyncCursorAsync(DateTimeOffset? lastPushedAt, long? lastPullSeq, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<Tokenmetry.Core.Sync.SyncDeviceInfo>> GetRemoteDevicesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Tokenmetry.Core.Sync.SyncDeviceInfo>>(Array.Empty<Tokenmetry.Core.Sync.SyncDeviceInfo>());
        public Task UpsertRemoteDevicesAsync(IReadOnlyList<Tokenmetry.Core.Sync.SyncDeviceInfo> devices, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteRemoteDeviceDataAsync(string deviceId, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpsertUsageFactsAsync(IReadOnlyList<UsageFact> facts, CancellationToken ct = default)
        {
            _facts.AddRange(facts);
            return Task.CompletedTask;
        }

        public Task ReplaceUsageFactsByDayAsync(IReadOnlyList<UsageFact> facts, CancellationToken ct = default)
        {
            ReplaceCalls++;
            return UpsertUsageFactsAsync(facts, ct);
        }

        public Task<IReadOnlyList<UsageFact>> GetUsageFactsAsync(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<UsageFact>>(_facts.ToList());
        }

        public Task UpsertSessionFactsAsync(IReadOnlyList<SessionFact> facts, CancellationToken ct = default)
        {
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<SessionFact>> GetSessionFactsAsync(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<SessionFact>>(new List<SessionFact>());
        }

        public Task DeleteDecompositionFactsAsync(CancellationToken ct = default)
        {
            return Task.CompletedTask;
        }
    }
}
