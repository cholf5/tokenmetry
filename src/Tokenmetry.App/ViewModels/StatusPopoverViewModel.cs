using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tokenmetry.App.Controls;
using Tokenmetry.App.Localization;
using Tokenmetry.App.Services;
using Tokenmetry.App.Tray;
using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Services;

namespace Tokenmetry.App.ViewModels;

/// <summary>弹层两态机（D-015 三态经 Q-011 修正）：Idle（实时，无 banner）/ Active（工作中 banner）。
/// banner 只承载分钟尺度的实时速率；日尺度异常（如今日花费超 7 日均值——全天为真的常驻事实）不再
/// 进 banner 抢占速率信息，归位到今日花费 KPI 徽标（<see cref="StatusPopoverViewModel.IsCostWarn"/>），
/// 两条正交信息并存。</summary>
public enum StatusPopoverState
{
    Idle,
    Active,
}

/// <summary>
/// 一轮刷新的速率取样（D-015 修正项 4）：全局与分 Agent 的 tokens/min。
/// 口径 = 相邻两轮今日 tokens 差值 ÷ 轮间隔；差值 ≤0（无增量 / 跨日回落重定基线）或间隔超过
/// <see cref="RefreshRateTracker.MaxInterval"/>（>1 分钟按卡定降级，90s 容纳调度抖动）时无速率。
/// <see cref="LastIncrementAt"/> = 最近一次有增量的轮次时刻（「最近活动 hh:mm」降级文案的数据源）。
/// </summary>
/// <param name="TokensPerMinute">全局速率（tokens/min）；无速率为 null（不伪造 0）。</param>
/// <param name="AgentRates">分 Agent 速率（tokens/min）；仅本轮有增量的 Agent 出现。</param>
/// <param name="LastIncrementAt">最近一次增量轮次时刻；尚无增量为 null。</param>
public sealed record RefreshRateSample(
    double? TokensPerMinute,
    IReadOnlyDictionary<string, double> AgentRates,
    DateTimeOffset? LastIncrementAt)
{
    public static RefreshRateSample Empty { get; } = new(null, new Dictionary<string, double>(), null);
}

/// <summary>
/// 全局速率跟踪器（D-015 修正项 4，挂 DashboardViewModel 的 RefreshRoundCompleted 逐轮喂样）：
/// 首轮只定基线不显速率（卡定「首轮无上一轮基线不显速率」）。分 Agent 的差值不在此处——
/// DashboardViewModel 只有总量回写，Agent 快照对由弹层 VM 自己的相邻两次查询结果配对
/// （<see cref="StatusPopoverViewModel.ComputeAgentRates"/>，同一差值÷间隔公式）。
/// 纯内存状态机，headless 可直测。
/// </summary>
internal sealed class RefreshRateTracker
{
    /// <summary>速率有效的前提是相邻轮间隔不超过它：刷新默认 1 分钟（卡定「>1 分钟降级」），
    /// 90s 容纳定时器/扫描的调度抖动；用户把刷新间隔调大到 2 分钟起即永不显速率（按卡降级）。</summary>
    public static readonly TimeSpan MaxInterval = TimeSpan.FromSeconds(90);

    /// <summary>速率有效的下限间隔：两个连续的定时器轮次至少相隔一个刷新间隔（默认 1 分钟）；
    /// 更近的相邻回写不是"两轮"——典型如启动时缓存热载 → 首轮扫描完成（间隔几秒，增量是离线
    /// 期间积累的全部用量，除以几秒会产出荒谬速率）。下限取 45s = 间隔一半，吸收定时器相位抖动。</summary>
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(45);

    private long _prevTotal = -1;
    private DateTimeOffset _prevAt;
    private DateTimeOffset? _lastIncrementAt;

    /// <summary>喂入一轮刷新终态的今日 tokens，返回本轮取样（全局速率 + 最近活动时刻）。
    /// 首次喂入只定基线（卡定「首轮无上一轮基线不显速率」）。</summary>
    public RefreshRateSample Feed(long totalTokens, DateTimeOffset at)
    {
        double? rate = null;
        if (_prevTotal >= 0)
        {
            var delta = totalTokens - _prevTotal;
            var interval = at - _prevAt;
            if (delta > 0 && interval >= MinInterval && interval <= MaxInterval)
            {
                rate = delta / interval.TotalMinutes;
                _lastIncrementAt = at;
            }
        }

        // 负增量（跨日回落 / 重扫口径变化）同样只重定基线，不产出速率
        _prevTotal = totalTokens;
        _prevAt = at;
        return new RefreshRateSample(rate, new Dictionary<string, double>(), _lastIncrementAt);
    }
}

/// <summary>
/// 弹层「主要 Agent」一行的展示模型（D-015；D-019 修正项 2 调右列）：品牌 logo 槽（I-034
/// agent-chip 同机制）、副题（有增量速率时「当前 X/min」，否则该 Agent 今日最近会话的
/// 「最近活动 hh:mm」，再无则空——不伪造活动时刻）、mini bar 值（口径同 DimensionRowViewModel：
/// TokenShare × 100）。右列单行「紧凑 tokens / 价格」（例 "1.14亿 / $3.97"，用户拍板格式，
/// 修正项 2 取代原千分位 + token 占比两行——占比信息由 bar 承载）：tokens 走
/// FormatCompactTokens（与 KPI/模型行同口径），价格走 FormatCost 四态（未知成本不冒充 0）。
/// 不可变小对象，由 <see cref="StatusPopoverViewModel"/> 整体替换集合触发绑定刷新。
/// </summary>
public sealed class StatusPopoverAgentRowViewModel
{
    public StatusPopoverAgentRowViewModel(
        string agentId,
        string name,
        long tokens,
        AggregatedCost cost,
        decimal? tokenShare,
        string subtitle,
        AgentIconService? agentIcons = null)
    {
        AgentId = agentId;
        Name = name;
        TokensCostText = TrendChart.FormatCompactTokens(tokens) + " / " + OverviewViewModel.FormatCost(cost);
        BarValue = tokenShare is { } share ? Math.Clamp((double)(share * 100m), 0d, 100d) : 0d;
        Subtitle = subtitle;
        var visual = (agentIcons ?? AgentIconService.BuiltInOnly).Resolve(name);
        LogoVendor = visual.LogoVendor;
        Glyph = visual.Glyph.ToString();
        CustomIcon = visual.CustomIcon;
    }

    /// <summary>Agent 键（采集来源名，Agent 行点击带它跳会话页——D-009 既有路由）。</summary>
    public string AgentId { get; }

    public string Name { get; }

    /// <summary>品牌伪类名（AgentChip.Logo 附加属性消费；未识别落 generic 散列字形兜底）。</summary>
    public string LogoVendor { get; }

    public string Glyph { get; }

    /// <summary>插件自定义图标（非 null 时经 AgentChip.CustomIcon 显示；内置 Agent 恒 null）。</summary>
    public IImage? CustomIcon { get; }

    /// <summary>右列单行文案「紧凑 tokens / 价格」（修正项 2 用户拍板格式；无成本数据为 "… / —"）。</summary>
    public string TokensCostText { get; }

    /// <summary>mini bar 值（0..100，token 占比口径）。</summary>
    public double BarValue { get; }

    /// <summary>副题（速率 / 最近活动；可空串 = 两种降级都不可得，行内省略不占位）。</summary>
    public string Subtitle { get; }
}

/// <summary>
/// 弹层「模型用量」一行的展示模型（D-019）：右列单行「紧凑 tokens / 价格」（例
/// "1.14亿 / $3.97"，修正项 3 统一与 Agent 行同格式——token 副题退场、成本占比文案退场，
/// 占比信息由 bar 承载）：tokens 走 FormatCompactTokens（与 KPI/Agent 行同口径），价格走
/// OverviewViewModel.FormatCost 四态诚实文案（未知成本不冒充 0）。mini bar 值 = CostShare × 100
/// （本行含未知成本时 CostShare 为 null → 空轨道，不伪造）。模型头像走 ModelAvatarResolver
/// （目录条目自定义头像跟随；无解析器 / 未关联名字回落名推断）。不可变小对象，由
/// <see cref="StatusPopoverViewModel"/> 整体替换集合触发绑定刷新。
/// </summary>
public sealed class StatusPopoverModelRowViewModel
{
    public StatusPopoverModelRowViewModel(
        string name,
        AggregatedCost cost,
        decimal? costShare,
        long tokens,
        Func<string, ModelAvatarVisual>? visualResolver)
    {
        Name = name;
        TokensCostText = TrendChart.FormatCompactTokens(tokens) + " / " + OverviewViewModel.FormatCost(cost);
        BarValue = costShare is { } share ? Math.Clamp((double)(share * 100m), 0d, 100d) : 0d;
        // 头像：目录条目自定义头像（图标选择器四模式）跟随；无解析器（样式预览）/未关联名字
        // 回落内置名推断。
        Avatar = visualResolver?.Invoke(name) ?? ModelAvatarVisual.FromName(name);
    }

    public string Name { get; }

    /// <summary>头像视觉（ModelChip.Avatar 附加属性消费；未识别落 generic 兜底）。</summary>
    public ModelAvatarVisual Avatar { get; }

    /// <summary>右列单行文案「紧凑 tokens / 价格」（修正项 3 与 Agent 行统一；无成本数据为 "… / —"）。</summary>
    public string TokensCostText { get; }

    /// <summary>mini bar 值（0..100，成本占比口径；含未知成本行空轨道）。</summary>
    public double BarValue { get; }
}

/// <summary>
/// D-015 状态栏快捷信息窗的内容层 VM：信息架构按原型锁定（头部状态灯 + 三格 KPI + Token 构成条
/// + 主要 Agent Top4 + footer 快捷入口），数据全走既有管线——KPI/构成/Agent 用
/// <see cref="IUsageQueryService"/> 今日窗口（与总览页同源同口径），速率用修正项 4 的差值口径
/// （全局速率挂 <see cref="DashboardViewModel.RefreshRoundCompleted"/> 逐轮喂样，分 Agent 用相邻两次
/// Agent 查询快照配对），异常接 <see cref="DashboardViewModel.AnomalyDetected"/> 同源信号落
/// 今日花费 KPI 徽标（Q-011：不进 banner 抢占速率）。
/// <para>线程纪律同 MainWindowViewModel：DashboardViewModel 的事件在线程池线程 raise，
/// 全部状态回写经 <see cref="RunOnUIThread"/> marshal 到 UI 线程；查询按序号防护（同
/// OverviewViewModel——弹层反复开关/轮次并发时旧响应在序号比对处丢弃）。</para>
/// <para>生命周期：壳层（D-016）创建并持有到进程结束；查询只发生在可见期（OnShown/OnHidden
/// 由壳层调用），速率/状态机不受可见性影响（轮次信号始终喂入，重新打开时状态即时正确）。
/// 轮次信号是「一轮刷新的终态」而非「今日总量变了」：Active 只能由下一轮的取样翻回 Idle，
/// 信号搭在 TodayTokens 的值变化上时，增量一停就没有下一拍，「正在工作」会一直挂着。
/// 导航回调由壳层注入（Action 单向，同 D-007 选型——VM 不反向引用外壳与弹窗）；null（测试/预览）
/// 时点击 no-op。Dispose 退订 DashboardViewModel（测试卫生；壳层持有场景随进程结束不退订）。</para>
/// </summary>
public partial class StatusPopoverViewModel : ViewModelBase, IDisposable
{
    /// <summary>Top4（卡定「主要 Agent Top4」，原型同款；总览环形是 Top6，弹层压缩视图取 4）。</summary>
    public const int TopAgentsCount = 4;

    /// <summary>模型用量 Top3（D-019：弹层压缩视图取 3，总览模型页是全表；按已知成本降序）。</summary>
    public const int TopModelsCount = 3;

    /// <summary>最近会话查询页大小（派生各 Agent 最近活动时刻用；40 行足够覆盖 Top4 Agent 的当日活动）。</summary>
    private const int LastActivityProbeSize = 40;

    private readonly IUsageQueryService? _query;
    private readonly DashboardViewModel? _dashboard;
    private readonly DateRangeService? _dateService;
    private readonly ModelAvatarResolver? _modelAvatars;

    /// <summary>Agent 图标解析（插件自定义图标，Task 7）；未注入（测试/预览）时纯内置映射。</summary>
    private readonly AgentIconService _agentIcons;
    private readonly Action<PageId>? _navigateToPage;
    private readonly Action<string>? _openAgentSessions;
    private readonly Action? _openSettings;
    private readonly RefreshRateTracker _rateTracker = new();

    /// <summary>加载序号：每次触发自增；跨 await 回来时序号不一致的响应直接丢弃（同 OverviewViewModel）。</summary>
    private int _loadSequence;

    private bool _visible;

    /// <summary>最近一次异常（今日花费 KPI 徽标内容，Q-011；下一次无异常的轮次清空）。</summary>
    private DashboardViewModel.AnomalyRaised? _pendingWarn;

    /// <summary>最近一次全局速率取样（轮次信号持续喂入，重新打开弹层时状态即时正确）。</summary>
    private RefreshRateSample _lastSample = RefreshRateSample.Empty;

    /// <summary>Agent 快照对（相邻两次查询的 tokens + 时刻），分 Agent 差值速率的基线。</summary>
    private Dictionary<string, long> _lastAgentTokens = new();
    private DateTimeOffset _lastAgentSnapshotAt = DateTimeOffset.MinValue;

    /// <summary>最近一次 Apply 定下的横幅归属（Active banner 标题的名字来源；null = 无正增量可得，
    /// 落通用标题）。归属只需回答「谁在长」，不设速率窗口——弹层刚打开、快照间隔超窗时也能指认
    /// （否则刚打开的横幅长期落不了名字）；定名口径见 <see cref="ResolveBannerAgent"/>。
    /// 速率值（Agent 行副题「当前 X/min」）不走此字段，由 Apply 内局部增量速率直供。</summary>
    private string? _lastBannerAgent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveText), nameof(StateClassActive))]
    private StatusPopoverState _state = StatusPopoverState.Idle;

    /// <summary>状态灯伪类绑定（视图 Ellipse.popover-live-dot 的 active 类切换；
    /// 灯只反映实时态，异常由 KPI 徽标承载——Q-011 撤除 warn 灯，不在灯上重演优先级抢占）。</summary>
    public bool StateClassActive => State == StatusPopoverState.Active;

    /// <summary>本轮扫描进行中（头部状态灯临时切「扫描中…」，与三态正交——数据不因扫描消失）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveText))]
    private bool _isScanning;

    // ── 两态 banner（Q-011：只承载实时速率，Idle 隐藏）──
    [ObservableProperty] private bool _isBannerVisible;
    [ObservableProperty] private string _bannerTitle = string.Empty;
    [ObservableProperty] private string _bannerSubtitle = string.Empty;

    // ── 今日花费异常徽标（Q-011：日尺度异常归位 KPI 花费格，与速率 banner 正交并存）──
    [ObservableProperty] private bool _isCostWarn;

    /// <summary>徽标紧凑文案：有 Ratio → 「↑{0:0.0}× 均值」，无 → 通用文案（不伪造倍数）。</summary>
    [ObservableProperty] private string _costWarnBadgeText = string.Empty;

    /// <summary>徽标 Tooltip 完整异常消息（raise 时刻按当时语言固化的串，同旧 BannerSubtitle 限制）。</summary>
    [ObservableProperty] private string _costWarnDetail = string.Empty;

    // ── KPI 三格（原型 .stats；标签/脚注走 Translations 直绑）──
    [ObservableProperty] private string _todayTokensText = "—";
    [ObservableProperty] private string _todayCostText = "—";
    [ObservableProperty] private string _cacheShareText = "—";

    // ── 构成条（三段占比权重 → ProportionalColumns 翻译成列定义 + 三张 metric 卡；口径同总览 Token 类型构成）──
    [ObservableProperty] private IReadOnlyList<double> _segmentShares = ZeroShares;
    [ObservableProperty] private string _inputTokensText = "—";
    [ObservableProperty] private string _inputShareText = "—";
    [ObservableProperty] private string _outputTokensText = "—";
    [ObservableProperty] private string _outputShareText = "—";
    [ObservableProperty] private string _cacheTokensText = "—";
    [ObservableProperty] private string _cacheSegShareText = "—";

    /// <summary>全零段宽（无数据轨道裸露，不伪造段）。</summary>
    private static readonly double[] ZeroShares = [0, 0, 0];

    // ── 主要 Agent Top4 ──
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTopAgents))]
    private IReadOnlyList<StatusPopoverAgentRowViewModel>? _topAgents;

    /// <summary>Agent 区有无数据（驱动「暂无数据」诚实空态行）。</summary>
    public bool HasTopAgents => TopAgents is { Count: > 0 };

    // ── 模型用量 Top3（D-019：按今日已知成本降序；无数据整块隐藏，不重复空态行）──
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTopModels))]
    private IReadOnlyList<StatusPopoverModelRowViewModel>? _topModels;

    /// <summary>模型区有无数据（驱动区块整体显隐）。</summary>
    public bool HasTopModels => TopModels is { Count: > 0 };

    /// <summary>头部状态灯文案（按态实时取串；语言切换经 Translations 绑定信号重算）。</summary>
    public string LiveText => State switch
    {
        StatusPopoverState.Active => Translations.Instance.PopoverLiveActive,
        _ => IsScanning ? Translations.Instance.PopoverScanning : Translations.Instance.PopoverLiveIdle,
    };

    public StatusPopoverViewModel(
        IUsageQueryService? query,
        DashboardViewModel? dashboard,
        DateRangeService? dateService,
        Action<PageId>? navigateToPage = null,
        Action<string>? openAgentSessions = null,
        Action? openSettings = null,
        ModelAvatarResolver? modelAvatars = null,
        AgentIconService? agentIcons = null)
    {
        _query = query;
        _dashboard = dashboard;
        _dateService = dateService;
        _modelAvatars = modelAvatars;
        _agentIcons = agentIcons ?? AgentIconService.BuiltInOnly;
        _navigateToPage = navigateToPage;
        _openAgentSessions = openAgentSessions;
        _openSettings = openSettings;

        if (_dashboard != null)
        {
            _dashboard.PropertyChanged += OnDashboardPropertyChanged;
            _dashboard.AnomalyDetected += OnAnomalyDetected;
            _dashboard.RefreshRoundCompleted += OnRefreshRoundCompleted;
            // 基线不在此处预喂：首轮真实刷新按"首轮"只定基线——卡定「首轮无上一轮基线不显速率」。
            // IsScanning 同步当前扫描态。
            IsScanning = _dashboard.IsLoading;
        }
    }

    public void Dispose()
    {
        if (_dashboard != null)
        {
            _dashboard.PropertyChanged -= OnDashboardPropertyChanged;
            _dashboard.AnomalyDetected -= OnAnomalyDetected;
            _dashboard.RefreshRoundCompleted -= OnRefreshRoundCompleted;
        }
    }

    // ── 壳层生命周期（D-016）：可见才查询，速率/状态机不受影响 ──

    public void OnShown()
    {
        _visible = true;
        _ = ReloadAsync();
    }

    public void OnHidden() => _visible = false;

    /// <summary>可见期标记（headless 测试「可见才查询」约定用）。</summary>
    internal bool VisibleForTest => _visible;

    // ── 点击行为（修正项 6：全部收敛既有导航，回调由壳层注入；null 时 no-op）──

    /// <summary>「打开完整统计」→ 总览页（主窗唤回由壳层的回调负责）。</summary>
    [RelayCommand]
    private void OpenStats() => _navigateToPage?.Invoke(PageId.Overview);

    /// <summary>footer「最近会话 →」→ 会话页（修正项 5：替换原型的「当前 Session」重复信息位）。</summary>
    [RelayCommand]
    private void OpenRecentSessions() => _navigateToPage?.Invoke(PageId.Sessions);

    /// <summary>头部 ⚙ → 设置页。</summary>
    [RelayCommand]
    private void OpenSettings() => _openSettings?.Invoke();

    /// <summary>「查看详情 →」→ Agent 统计页。</summary>
    [RelayCommand]
    private void OpenAgentDetails() => _navigateToPage?.Invoke(PageId.Agents);

    /// <summary>模型行点击 → 模型统计页（D-019：会话页无按模型筛选的既有路由，收敛到模型页）。</summary>
    [RelayCommand]
    private void OpenModels() => _navigateToPage?.Invoke(PageId.Models);

    /// <summary>Agent 行点击 → 会话页带该 Agent 筛选（D-009 既有路由，经壳层回调）。</summary>
    [RelayCommand]
    private void OpenAgentRow(string? agentId)
    {
        if (!string.IsNullOrEmpty(agentId))
        {
            _openAgentSessions?.Invoke(agentId);
        }
    }

    // ── 数据装载 ──

    /// <summary>按今日窗口重查 KPI / 构成 / Agent / 最近会话（序号防护；无查询服务（纯预览）时 no-op）。
    /// 失败保留旧值不静默改写为空——弹层是状态展示面，下一轮刷新会自动重试（stderr 最小诊断，同
    /// LoadAgentOptionsAsync 约定）。</summary>
    public Task ReloadAsync() => ReloadAsyncAt(DateTimeOffset.Now);

    /// <summary>带快照时刻的重查：分 Agent 速率的时间基准用触发它的那轮刷新终态时刻（比"查完那一刻"
    /// 更接近相邻两轮的真实间隔）。internal 供测试注入合成时刻。P0-2 起经复合快照入口一次装载
    /// KPI/构成/Agent/模型（单次 facts + 单次 sessions 全表读）；最近活动探针（会话头几页）口径
    /// 不同（跨日排序取最近），仍单独走 GetSessionsAsync。</summary>
    internal async Task ReloadAsyncAt(DateTimeOffset snapshotAt)
    {
        if (_query is null || _dateService is null)
        {
            return;
        }

        var sequence = ++_loadSequence;
        var today = _dateService.Today();
        var filter = new UsageQueryFilter { FromDay = today, ToDay = today };
        try
        {
            var snapshot = await _query.GetOverviewSnapshotAsync(filter);
            if (sequence != _loadSequence)
            {
                return;
            }

            // 最近活动探针：不限今日、按最近活动排序的会话头几页——派生各 Agent 的最近活动时刻
            //（当日才显示 hh:mm；跨日活动不显示时间，诚实留空）
            var sessions = await _query.GetSessionsAsync(new SessionListQuery
            {
                SortBy = SessionSortField.LastSeenAt,
                SortDescending = true,
                Page = 1,
                PageSize = LastActivityProbeSize,
            });
            if (sequence != _loadSequence)
            {
                return;
            }

            Apply(snapshot.Kpi, snapshot.Daily, snapshot.Agents, snapshot.Models, sessions, snapshotAt);
        }
        catch (Exception ex)
        {
            if (sequence == _loadSequence)
            {
                Console.Error.WriteLine($"[Tokenmetry] 状态栏弹层刷新失败（保留旧值，下轮重试）：{ex.Message}");
            }
        }
    }

    private void Apply(UsageKpiResult kpi, IReadOnlyList<DailyUsagePoint> daily,
        IReadOnlyList<DimensionUsageRow> agents, IReadOnlyList<DimensionUsageRow> models,
        SessionListResult sessions, DateTimeOffset snapshotAt)
    {
        var t = Translations.Instance;
        // 今日 KPI：零 token 显 "—"（诚实：无数据不冒充 0）；成本/占比沿用既有四态文案
        TodayTokensText = kpi.TotalTokens > 0 ? TrendChart.FormatCompactTokens(kpi.TotalTokens) : "—";
        TodayCostText = OverviewViewModel.FormatCost(kpi.Cost);
        CacheShareText = OverviewViewModel.FormatShare(kpi.CacheReadShare);

        // 构成三段：口径同 OverviewViewModel.CreateTokenTypeSegments（Input=未缓存输入 /
        // 输出 / 缓存读写合并段；契约证据见该处注释），条与卡同源一次计算。
        long input = 0, output = 0, cache = 0;
        foreach (var point in daily)
        {
            input += point.InputTokens;
            output += point.OutputTokens;
            cache += point.CacheCreationTokens + point.CacheReadTokens;
        }

        var total = input + output + cache;
        SegmentShares = total > 0
            ? new[] { 100d * input / total, 100d * output / total, 100d * cache / total }
            : ZeroShares;
        (InputTokensText, InputShareText) = SegmentTexts(t, input, total);
        (OutputTokensText, OutputShareText) = SegmentTexts(t, output, total);
        (CacheTokensText, CacheSegShareText) = SegmentTexts(t, cache, total);

        // Agent Top4 + 副题（分 Agent 速率：与上次查询快照配对；最近活动：最近会话查询派生）
        var currentTokens = agents.ToDictionary(a => a.Key, a => a.TotalTokens);
        var agentRates = ComputeAgentRates(_lastAgentTokens, _lastAgentSnapshotAt, currentTokens, snapshotAt);
        var agentDeltas = ComputeAgentDeltas(_lastAgentTokens, currentTokens);
        // 上次快照能否代表「上一轮」：有快照且间隔在速率窗口内才是相邻两轮的配对；超窗（弹层久关
        // 重开的首轮）/ 缺席时增量是整个关闭期的累计，归属改按最近活动定名（ResolveBannerAgent）
        var previousSnapshotIsFresh = _lastAgentTokens.Count > 0
            && _lastAgentSnapshotAt != DateTimeOffset.MinValue
            && snapshotAt - _lastAgentSnapshotAt <= RefreshRateTracker.MaxInterval;

        var lastActiveByAgent = sessions.Rows
            .GroupBy(r => r.Agent)
            .ToDictionary(g => g.Key, g => g.Max(r => r.LastSeenAt));

        _lastAgentTokens = currentTokens;
        _lastAgentSnapshotAt = snapshotAt;
        _lastBannerAgent = ResolveBannerAgent(agentDeltas, previousSnapshotIsFresh, lastActiveByAgent);

        TopAgents = agents
            .Where(a => a.TotalTokens > 0)
            .OrderByDescending(a => a.TotalTokens)
            .Take(TopAgentsCount)
            .Select(a => new StatusPopoverAgentRowViewModel(
                a.Key,
                a.Key,
                a.TotalTokens,
                a.Cost,
                a.TokenShare,
                BuildRowSubtitle(t, a.Key, agentRates, lastActiveByAgent, snapshotAt),
                _agentIcons))
            .ToList();

        IsNoData = kpi.TotalTokens == 0 && total == 0 && TopAgents.Count == 0;

        // 模型用量 Top3（D-019）：按已知成本降序（KnownCostUsd null = 未知成本，-1 哨兵沉底——
        // 低于任何已知成本含"已知为零"；同档按 tokens 降序）。占比/条直接吃 CostShare（本行含
        // 未知成本时服务侧即 null → "—"/空轨道，不伪造）。
        TopModels = models
            .Where(m => m.TotalTokens > 0)
            .OrderByDescending(m => m.Cost.KnownCostUsd ?? -1m)
            .ThenByDescending(m => m.TotalTokens)
            .Take(TopModelsCount)
            .Select(m => new StatusPopoverModelRowViewModel(
                m.Key,
                m.Cost,
                m.CostShare,
                m.TotalTokens,
                _modelAvatars is { } avatars ? avatars.Resolve : null))
            .ToList();

        // banner 的增量归属吃本 Apply 的新鲜 Agent 增量（轮次信号先于查询完成，归属滞后一轮时在此校正）
        RecomputeState();
    }

    /// <summary>弹层「暂无数据」诚实空态（KPI/构成/Agent 全零——首轮扫描完成但今日无记录）。</summary>
    [ObservableProperty]
    private bool _isNoData;

    /// <summary>单段 metric 卡文案：无基数（总 token 为 0）→ "—"/"—"（不伪造 0）。</summary>
    private static (string Tokens, string Share) SegmentTexts(Translations t, long value, long total)
        => total > 0
            ? (value.ToString("N0", CultureInfo.InvariantCulture),
               (100d * value / total).ToString("F1", CultureInfo.InvariantCulture) + "%")
            : ("—", "—");

    /// <summary>Agent 行副题（修正项 4 口径）：本轮有增量 → 「当前 X/min」；否则该 Agent 当日最近
    /// 会话 → 「最近活动 hh:mm」；再无 → 空串（行内省略，不伪造时刻）。</summary>
    private static string BuildRowSubtitle(
        Translations t,
        string agentKey,
        IReadOnlyDictionary<string, double> agentRates,
        IReadOnlyDictionary<string, DateTimeOffset> lastActiveByAgent,
        DateTimeOffset now)
    {
        if (agentRates.TryGetValue(agentKey, out var rate) && rate > 0)
        {
            var rateText = TrayStatusText.FormatTokens((long)Math.Round(rate)) + "/min";
            return string.Format(t.PopoverRowRateFormat, rateText);
        }

        if (lastActiveByAgent.TryGetValue(agentKey, out var at) && at.LocalDateTime.Date == now.LocalDateTime.Date)
        {
            return string.Format(t.PopoverRowLastActiveFormat, at.LocalDateTime);
        }

        return string.Empty;
    }

    /// <summary>
    /// 分 Agent 差值速率（修正项 4 同一公式用在 Agent 快照对上）：相邻两次查询间隔 ≤
    /// <see cref="RefreshRateTracker.MaxInterval"/> 且增量 &gt;0 → tokens/min。首次出现 / 消失 / 回落的
    /// Agent 不产出速率（无同源基线，不伪造）；基线整体替换为新快照。
    /// internal 纯函数供测试对账。
    /// </summary>
    internal static IReadOnlyDictionary<string, double> ComputeAgentRates(
        IReadOnlyDictionary<string, long> previous,
        DateTimeOffset previousAt,
        IReadOnlyDictionary<string, long> current,
        DateTimeOffset now)
    {
        var rates = new Dictionary<string, double>();
        var interval = now - previousAt;
        if (previous.Count > 0 && interval >= RefreshRateTracker.MinInterval && interval <= RefreshRateTracker.MaxInterval)
        {
            foreach (var (key, tokens) in current)
            {
                if (previous.TryGetValue(key, out var prev))
                {
                    var delta = tokens - prev;
                    if (delta > 0)
                    {
                        rates[key] = delta / interval.TotalMinutes;
                    }
                }
            }
        }

        return rates;
    }

    /// <summary>
    /// 横幅归属候选集（与 <see cref="ComputeAgentRates"/> 同一对快照，但不设间隔窗口）：
    /// 自上次 Agent 快照以来有正增量的 Agent 及其增量。上次快照缺席的 Agent 按现值全量计增量
    ///（今日窗口语义：上次缺席 = 今日尚无记录 ⟹ 现值全部产生于间隔内）。零增量 / 回落不产出。
    /// 定名口径见 <see cref="ResolveBannerAgent"/>。internal 纯函数供测试对账。
    /// </summary>
    internal static IReadOnlyDictionary<string, long> ComputeAgentDeltas(
        IReadOnlyDictionary<string, long> previous,
        IReadOnlyDictionary<string, long> current)
    {
        var deltas = new Dictionary<string, long>();
        foreach (var (key, tokens) in current)
        {
            var delta = previous.TryGetValue(key, out var prev) ? tokens - prev : tokens;
            if (delta > 0)
            {
                deltas[key] = delta;
            }
        }

        return deltas;
    }

    /// <summary>
    /// 横幅归属（「X 正在工作」的 X；null = 无候选，调用方落通用标题）。候选 = 自上次 Agent 快照以来
    /// 有正增量的 Agent（<see cref="ComputeAgentDeltas"/>）——归属只需回答「谁在长」，速率值才需要
    /// 窗口防荒谬，两者解耦后超窗场景照常指认。
    /// <list type="bullet">
    /// <item>上次快照新鲜（相邻两轮的配对）→ 正增量最大者：增量就是这一轮的长势。</item>
    /// <item>上次快照陈旧（弹层久关重开的首轮 / 上次缺席）→ 增量是整个关闭期的累计，最大者未必是
    /// 此刻在长的人：远端 Agent 早先干了大活、早已停下，本机 Agent 此刻才刚开工，累计口径会把名字
    /// 钉在早已停下的那个身上（要一轮之后才校正，而用户恰恰是重开那一刻在看）。此时在候选里改按
    /// 「最近活动」定名（会话探针的 LastSeenAt，与行副题「最近活动 hh:mm」同源）；最大增量者没有
    /// 会话数据时无从证伪，维持原判。</item>
    /// </list>
    /// internal 纯函数供测试对账。
    /// </summary>
    internal static string? ResolveBannerAgent(
        IReadOnlyDictionary<string, long> deltas,
        bool previousSnapshotIsFresh,
        IReadOnlyDictionary<string, DateTimeOffset> lastActiveByAgent)
    {
        if (deltas.Count == 0)
        {
            return null;
        }

        var topAgent = deltas
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .First()
            .Key;
        if (previousSnapshotIsFresh || !lastActiveByAgent.ContainsKey(topAgent))
        {
            return topAgent;
        }

        // 候选里最近活动的那个（并列按增量、键序数定死，不随字典枚举序漂移）
        return deltas
            .Where(kv => lastActiveByAgent.ContainsKey(kv.Key))
            .OrderByDescending(kv => lastActiveByAgent[kv.Key])
            .ThenByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .First()
            .Key;
    }

    // ── 刷新线信号（DashboardViewModel，线程池线程 raise → marshal）──

    private void OnDashboardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_dashboard is null)
        {
            return;
        }

        // 扫描中灯：Status=="refreshing"（或 IsLoading）置位；轮次终态（ok/no data/error）复位。
        // 今日 tokens 的 PropertyChanged 不在这里处理——值变化信号当不了轮次信号（总量不变不触发），
        // 速率机吃 OnRefreshRoundCompleted。
        if (e.PropertyName is nameof(DashboardViewModel.Status) or nameof(DashboardViewModel.IsLoading))
        {
            var scanning = _dashboard.IsLoading || _dashboard.Status == "refreshing";
            RunOnUIThread(() => IsScanning = scanning);
        }
    }

    /// <summary>轮次终态（成功 / 零数据 / 失败各恰好一次，且先于同轮异常事件）→ 统一喂样。</summary>
    private void OnRefreshRoundCompleted(object? sender, EventArgs e)
    {
        if (_dashboard is null)
        {
            return;
        }

        var tokens = _dashboard.TodayTokens;
        RunOnUIThread(() => HandleTodayTokensRound(tokens, DateTimeOffset.Now));
    }

    /// <summary>一轮刷新终态的统一处理（生产路径 = <see cref="DashboardViewModel.RefreshRoundCompleted"/>，
    /// 每轮恰好一次，与今日总量是否变化无关）：清上轮 Warn（无异常的轮次把它带回 Idle/Active；
    /// 同轮新异常的事件晚于轮次信号，会随后再置回）→ 喂速率跟踪器 → 重算状态 → 可见期重查。
    /// 今日 tokens 与上一轮相同的轮次同样走到这里：差值 ≤0 → 无速率 → Idle，「正在工作」横幅随增量
    /// 停止而在这一轮收起——这是 Active → Idle 的唯一出口。零数据 / 失败轮没有新总量，喂的是
    /// dashboard 上一轮的值：同样按「本轮无增量」落 Idle，不让上一轮的 Active 取样在扫描失败期间
    /// 挂成「正在工作」。
    /// internal 时间戳入参供测试/预览注入（真实轮次由轮次信号驱动）。</summary>
    internal void HandleTodayTokensRound(long todayTokens, DateTimeOffset at)
    {
        _pendingWarn = null;
        _lastSample = _rateTracker.Feed(todayTokens, at);
        RecomputeState();
        if (_visible)
        {
            _ = ReloadAsyncAt(at);
        }
    }

    private void OnAnomalyDetected(object? sender, DashboardViewModel.AnomalyRaised anomaly) =>
        RunOnUIThread(() => NoteAnomaly(anomaly.Message, anomaly.Ratio));

    /// <summary>注入一条异常（今日花费 KPI 徽标，Q-011）：真实路径来自 DashboardViewModel.AnomalyDetected
    /// 同源信号，internal 直注入供 headless 测试与样式预览演示；ratio 供徽标紧凑倍数文案（无则通用文案）。</summary>
    internal void NoteAnomaly(string message, decimal? ratio = null)
    {
        _pendingWarn = new DashboardViewModel.AnomalyRaised(message, ratio);
        RecomputeState();
    }

    /// <summary>两态机（Q-011 修正 D-015 三态）：Active（本轮有增量速率，banner）&gt; Idle（无 banner）。
    /// 异常不再进 banner（D-015 的 Warn 态撤除）——日累计型异常全天下沉为常驻事实，曾把转瞬即逝的
    /// 速率信息整日挤掉（D-015 注释「下一轮无异常的刷新清回」对它不成立）；归位 KPI 花费格徽标后并存。
    /// 清除点不变：无异常的轮次喂入处（OnDashboardPropertyChanged）先清 _pendingWarn 再重算——
    /// 同轮新异常（事件晚于轮次信号）会再置回。</summary>
    private void RecomputeState()
    {
        if (_lastSample.TokensPerMinute is { } rate)
        {
            State = StatusPopoverState.Active;
            IsBannerVisible = true;
            // 增量归属由最近一次 Apply 定名（ResolveBannerAgent：不受速率 45–90s 窗口约束——弹层
            // 刚打开、快照间隔超窗时也指认得出「谁在长」）。无正增量可得（首轮 Apply 前 / 全体
            // 回落）时给通用标题。
            BannerTitle = _lastBannerAgent is { } topAgent
                ? string.Format(Translations.Instance.PopoverActiveBannerTitleFormat, topAgent)
                : Translations.Instance.PopoverActiveBannerTitle;
            BannerSubtitle = string.Format(
                Translations.Instance.PopoverActiveBannerSubtitleFormat,
                TrayStatusText.FormatTokens((long)Math.Round(rate)) + "/min");
        }
        else
        {
            State = StatusPopoverState.Idle;
            IsBannerVisible = false;
        }

        RefreshCostWarn();
    }

    /// <summary>异常徽标派生（Q-011）：有 Ratio → 紧凑倍数文案，无 → 通用文案（不伪造倍数）；
    /// Tooltip 挂完整异常消息。语言切换经 OnLanguageChanged → RecomputeState 重算徽标文案
    /// （详情消息是 raise 时刻按当时语言固化的串，与旧 BannerSubtitle 同限制）。</summary>
    private void RefreshCostWarn()
    {
        if (_pendingWarn is not { } warn)
        {
            IsCostWarn = false;
            CostWarnBadgeText = string.Empty;
            CostWarnDetail = string.Empty;
            return;
        }

        var t = Translations.Instance;
        IsCostWarn = true;
        CostWarnBadgeText = warn.Ratio is { } ratio
            ? string.Format(t.PopoverCostWarnBadgeFormat, ratio)
            : t.PopoverCostWarnBadge;
        CostWarnDetail = warn.Message;
    }

    /// <summary>语言切换重译派生文案（LiveText / banner 标题等由 Translations 取串的属性）。</summary>
    internal void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(LiveText));
        RecomputeState();
    }

    private static void RunOnUIThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }
}
