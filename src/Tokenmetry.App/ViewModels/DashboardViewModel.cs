using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tokenmetry.App.Localization;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Services;
using Tokenmetry.Core.Abstractions;

namespace Tokenmetry.App.ViewModels;

/// <summary>
/// 后台采集刷新锚点（Q-002 定案）：旧 DashboardView 已删除，本 VM <b>不再挂载任何视图</b>，
/// 以纯 headless VM 保留——它是刷新线的行为锚点，删除会改变采集线语义：
/// <list type="bullet">
/// <item>BackgroundRefreshWiring.Attach(dashboard, shell) → RefreshCommand：定时器 / 启动首刷 /
///       设置页「重新扫描」三条触发共用同一轮（P0 回归锁 Di_settings_rescan_drives_real_dashboard_refresh_line）；</item>
/// <item>RefreshAsync 内 = 本地采集 facts 直解析（GetDailyUsageAsync）+ 非 facts 持久化源的落库 +
///       成本异常检测（AnomalyDetector → AnomalyDetected 事件，弹层 KPI 徽标消费；in-app toast
///       通知通道 Q-016 整体删除——日累计异常全天为真，分钟级刷新下重弹扰民）；</item>
/// <item>成败口径：Status == "error" 即本轮失败（接线层据此向设置页如实上报）。</item>
/// <item><see cref="RefreshRoundCompleted"/>：每轮终态恰好发一次（成功 / 零数据 / 失败都发），
///       先于同轮 <see cref="AnomalyDetected"/>——弹层速率机（「正在工作」横幅）的轮次信号。</item>
/// </list>
/// 构造时机<b>只热缓存</b>（LoadFromCacheAsync，fire-and-forget），不自触发扫描：首轮采集刷新由
/// App 启动路径 BeginStartupDataRefreshAsync 唯一持有（毫秒级后必然触发且负责初始化遮罩）。
/// 旧版在缓存为空（首次使用）时于构造时机内联 RefreshAsync——本 VM 在 UI 线程上构造，整条
/// 采集管道的续体随之逐段排回 UI 线程，首启窗口冻到扫描结束，且与启动首刷构成双重轮次；
/// 该行为已删除（调用方线程防护由 LocalIngestionDataSource 公共入口的 Task.Run 兜底）。
/// KPI 状态属性（TodayCostUsd 等）仅被本类 Status/HasData 计算与测试消费，无 UI 展示；
/// 若未来需要拆轻量 RefreshCoordinator，须先迁移上述三点并保住 BackgroundRefreshServiceTests
/// 与 SettingsPageTests 的 P0 回归锁。
/// </summary>
public partial class DashboardViewModel : ViewModelBase
{
    private readonly DashboardService _dashboardService;
    private readonly CacheService _cacheService;
    private readonly IUsageDataSource _dataSource;
    private readonly AnomalyDetector _anomalyDetector;
    private readonly DateRangeService _dateService;
    private readonly AppSettings _settings;

    [ObservableProperty]
    private decimal _todayCostUsd;

    [ObservableProperty]
    private decimal _weekCostUsd;

    [ObservableProperty]
    private decimal _monthCostUsd;

    [ObservableProperty]
    private long _todayTokens;

    /// <summary>今日缓存读取占比（0~1；无今日数据 / 零 token 为 null）。托盘 tooltip 摘要行消费。</summary>
    [ObservableProperty]
    private decimal? _todayCacheReadShare;

    [ObservableProperty]
    private string _latestDataDate = string.Empty;

    [ObservableProperty]
    private decimal _latestDayCostUsd;

    [ObservableProperty]
    private long _latestDayTokens;

    [ObservableProperty]
    private decimal _allTimeCostUsd;

    [ObservableProperty]
    private long _allTimeTokens;

    [ObservableProperty]
    private string _status = "loading";

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _hasData;

    [ObservableProperty]
    private bool _hasHistoricalData;

    [ObservableProperty]
    private bool _hasCurrentPeriodData;

    [ObservableProperty]
    private bool _shouldShowHistoricalOnlyHint;

    [ObservableProperty]
    private string _historicalOnlyHint = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDebugInfoVisible))]
    private string _debugInfo = string.Empty;

    public bool IsDebugInfoVisible => _settings.ShowDebugInfo && !string.IsNullOrWhiteSpace(DebugInfo);

    /// <summary>异常检测的展示载荷（D-015；Q-011 增 Ratio、Q-016 删 Title）：用户文案在 raise 点
    /// 按 Kind 取串（FormatAnomalyMessage 同口径），订阅方直接展示，不再接触 Core 数据结构；
    /// Ratio = 检测器原始倍率（仅 daily_cost_spike 有值），供弹层徽标紧凑倍数文案，无则 null。</summary>
    public sealed record AnomalyRaised(string Message, decimal? Ratio = null);

    /// <summary>
    /// AnomalyDetector 既有输出的同源信号（D-015 弹层消费；Q-011 起落今日花费 KPI 徽标）：
    /// RefreshAsync 内检测到异常时逐条 raise。Q-016 删除 in-app toast 通知通道后，本事件是异常的
    /// 唯一出口——订阅方（状态栏弹层徽标）是"当前状态"的展示面，无异常轮次清、异常轮次置回。
    /// </summary>
    public event EventHandler<AnomalyRaised>? AnomalyDetected;

    /// <summary>
    /// 一轮采集刷新的终态信号：<see cref="RefreshAsync"/> 每轮恰好发一次，成功 / 零数据 / 失败三种结局
    /// 都发，且先于本轮 <see cref="AnomalyDetected"/>（弹层在轮次信号处清上一轮徽标，顺序反了会吞掉
    /// 本轮异常）。不能拿 <see cref="TodayTokens"/> 的 PropertyChanged 顶替：那是值变化信号——今日总量
    /// 一停（没有 Agent 在干活）就不再触发，订阅方最后一次 Active 取样永久挂账，「X 正在工作」横幅
    /// 停不下来。失败 / 零数据轮同样发：订阅方据此把上一轮取样按「本轮无增量」翻回 Idle，不让
    /// 「正在工作」在扫描失败期间挂死。
    /// </summary>
    public event EventHandler? RefreshRoundCompleted;

    public DashboardViewModel(
        DashboardService dashboardService,
        CacheService cacheService,
        IUsageDataSource dataSource,
        AnomalyDetector anomalyDetector,
        DateRangeService dateService,
        AppSettings settings)
    {
        _dashboardService = dashboardService;
        _cacheService = cacheService;
        _dataSource = dataSource;
        _anomalyDetector = anomalyDetector;
        _dateService = dateService;
        _settings = settings;
        // 构造时机只热缓存（CacheService 公共入口自身已 Task.Run 隔离，UI 线程构造安全）；
        // 首轮采集刷新不在构造时机触发——首轮归 BeginStartupDataRefreshAsync（见类注释）。
        _ = LoadFromCacheAsync();
    }

    private async Task LoadFromCacheAsync()
    {
        var rows = await _cacheService.GetDailyRowsAsync();
        if (rows.Count > 0)
        {
            UpdateFromDashboard(_dashboardService.BuildDashboard(rows));
        }
    }

    private void UpdateFromDashboard(DashboardSummary summary)
    {
        TodayCostUsd = summary.TodayCostUsd;
        WeekCostUsd = summary.WeekCostUsd;
        MonthCostUsd = summary.MonthCostUsd;
        TodayTokens = summary.TodayTokens;
        TodayCacheReadShare = summary.TodayCacheReadShare;
        LatestDataDate = summary.LatestDataDate;
        LatestDayCostUsd = summary.LatestDayCostUsd;
        LatestDayTokens = summary.LatestDayTokens;
        AllTimeCostUsd = summary.AllTimeCostUsd;
        AllTimeTokens = summary.AllTimeTokens;
        Status = summary.Status;
        HasHistoricalData = HasHistoricalDataAvailable(summary);
        HasCurrentPeriodData = HasCurrentPeriodDataAvailable(summary);
        ShouldShowHistoricalOnlyHint = ShouldShowHistoricalOnlyHintFor(summary);
        HistoricalOnlyHint = ShouldShowHistoricalOnlyHint
            ? "当前周期暂无用量，但缓存中存在历史记录。请查看下方最近一天和历史累计数据。"
            : string.Empty;
        HasData = HasHistoricalData || HasCurrentPeriodData;
    }

    public static bool HasHistoricalDataAvailable(DashboardSummary summary)
    {
        return !string.IsNullOrWhiteSpace(summary.LatestDataDate) || summary.AllTimeCostUsd > 0 || summary.AllTimeTokens > 0;
    }

    public static bool HasCurrentPeriodDataAvailable(DashboardSummary summary)
    {
        return summary.TodayCostUsd > 0 || summary.WeekCostUsd > 0 || summary.MonthCostUsd > 0 || summary.TodayTokens > 0;
    }

    public static bool ShouldShowHistoricalOnlyHintFor(DashboardSummary summary)
    {
        return HasHistoricalDataAvailable(summary) && !HasCurrentPeriodDataAvailable(summary);
    }

    /// <summary>异常通知用户文案（internal 供测试对账）：daily_cost_spike → Translations 取串
    /// （{0}=统计天数，{1}=倍数，InvariantCulture 与全应用数值口径一致）；未知 Kind 回落数据层原文。</summary>
    internal static string FormatAnomalyMessage(AnomalyNotice anomaly, int historyDays) => anomaly.Kind switch
    {
        "daily_cost_spike" => string.Format(
            CultureInfo.InvariantCulture,
            Translations.Instance.AnomalyCostSpikeFormat,
            historyDays,
            anomaly.Ratio),
        _ => anomaly.Message,
    };

    [RelayCommand]
    public async Task RefreshAsync()
    {
        IsLoading = true;
        Status = "refreshing";
        DebugInfo = string.Empty;
        // 本轮异常先收集、轮次终态信号之后再逐条 raise（RefreshRoundCompleted 契约：先于同轮异常）
        var detectedAnomalies = new List<AnomalyRaised>();
        try
        {
            var rows = await _dataSource.GetDailyUsageAsync();
            DebugInfo = $"获取到 {rows.Count} 条数据记录";

            if (rows.Any())
            {
                // 本地采集源（I-005）已在数据源内部写 facts 并读回，再走 SaveDailyRowsAsync 会把
                // full 粒度行有损重分解为 CLI 形状的分解行；仅自持持久化的源需要调用方落库。
                if (!_dataSource.PersistsFacts)
                {
                    await _cacheService.SaveDailyRowsAsync(rows);
                }

                var dashboard = _dashboardService.BuildDashboard(rows);
                UpdateFromDashboard(dashboard);

                // 检测异常（Q-016：in-app toast 通道删除，异常唯一出口 = AnomalyDetected 事件 → 弹层徽标）
                var today = rows.FirstOrDefault(r => r.Date == _dateService.Today()) ?? new DailyUsageSummary();
                var recentHistory = rows.Take(7).ToList();
                var anomalies = _anomalyDetector.DetectAnomalies(today, recentHistory, minAbsoluteCost: 0.05m);

                foreach (var anomaly in anomalies)
                {
                    // 用户可见文案在 App 层按 Kind 实时取串（Core 的 AnomalyNotice.Message 是
                    // 数据层细节，不直接展示——语言跟随 UI）；未知 Kind 如实回落原文。
                    detectedAnomalies.Add(new AnomalyRaised(
                        FormatAnomalyMessage(anomaly, recentHistory.Count),
                        anomaly.Ratio));
                }
            }
            else
            {
                Status = "no data";
                HasData = false;
            }
        }
        catch (Exception ex)
        {
            Status = "error";
            DebugInfo = $"错误: {ex.Message}";
            HasData = false;
        }
        finally
        {
            IsLoading = false;
        }

        // 轮次终态：ok / no data / error 三种结局都恰好发一次（try/catch 之外，一轮内不会被发两次）
        RefreshRoundCompleted?.Invoke(this, EventArgs.Empty);
        foreach (var anomaly in detectedAnomalies)
        {
            AnomalyDetected?.Invoke(this, anomaly);
        }
    }
}
