using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tokenmetry.App.Controls;
using Tokenmetry.App.Localization;
using Tokenmetry.App.Services;
using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;

namespace Tokenmetry.App.ViewModels;

/// <summary>
/// 顶栏时间范围选择器（D-020）VM：档位清单 + 自定义范围 drill-in 面板。
/// <para>选择面只负责选：内置档 / 用户预设选中即生效；「自定义范围…」进入面板，面板内编辑的是
/// 草稿（<see cref="DraftFromDate"/>/<see cref="DraftToDate"/>），只有「应用」才经
/// <see cref="FilterStateService.ApplyCustomRange"/> 原子提交（两端一次写入、页面只重查一次）。
/// 取消/返回/点层外关闭都不改变筛选——旧版选「自定义」哨兵立即切档、之后每改一个 DatePicker
/// 都全页重查的抖动由此消失。</para>
/// <para>预设的增删改仍在独立管理弹窗（<see cref="TimePresetManagerViewModel"/>）里；
/// 预设服务未注入（测试隔离构造）时管理入口诚实隐藏（IsManageAvailable=false），选择弹层照常可用。</para>
/// <para>自定义档不再作为可选项混在清单里：它在清单底部有独立入口（<see cref="CustomEntrySummary"/>
/// 在生效时显示当前区间），点进去是面板而不是直接切档。</para>
/// </summary>
public partial class TimeRangePickerViewModel : ViewModelBase, IDisposable
{
    private static readonly string[] IsoDateFormats = ["yyyy-MM-dd"];

    private readonly TimeRangePresetService? _presets;

    /// <summary>数据密度时间轴的数据源（可选：隔离测试/分享海报不注入时时间轴诚实隐藏）。</summary>
    private readonly IUsageQueryService? _usageQuery;

    private IReadOnlyList<TimeRangeOption> _presetOptions = [];
    private DateTime? _draftFromDate;
    private DateTime? _draftToDate;
    private bool _fromParseFailed;
    private bool _toParseFailed;
    private bool _syncingDraftText;

    // ── 时间轴（P2）：按「非时间筛选签名」缓存；异步按代取消/丢弃，拖动只改草稿不查库 ──
    private CancellationTokenSource? _timelineCts;
    private int _timelineGeneration;
    private Task? _timelineLoadTask;
    private string? _timelineInFlightSignature;
    private string? _timelineLoadedSignature;
    private DateOnly[] _timelineDataDays = [];
    private Dictionary<DateOnly, TimelineDayValue> _timelineDayValues = [];

    public TimeRangePickerViewModel(
        FilterStateService filters,
        TimeRangePresetService? presets,
        IUsageQueryService? usageQuery = null)
    {
        FilterState = filters ?? throw new ArgumentNullException(nameof(filters));
        _presets = presets;
        _usageQuery = usageQuery;
        FilterState.PropertyChanged += OnFilterPropertyChanged;
        RefreshPresetOptions();
    }

    /// <summary>全局筛选状态（档位选择 / 自定义日期的绑定面）。</summary>
    public FilterStateService FilterState { get; }

    /// <summary>预设管理可用性：预设服务未注入时诚实隐藏管理入口（选择弹层不受影响）。</summary>
    public bool IsManageAvailable => _presets is not null;

    /// <summary>预设服务（管理弹窗的数据源）；未注入时为 null。仅供控件代码后置打开管理窗。</summary>
    public TimeRangePresetService? PresetService => _presets;

    /// <summary>清单里的可选项：内置档 + 用户预设（自定义哨兵不再混入，改走底部独立入口）。</summary>
    public IReadOnlyList<TimeRangeOption> PresetOptions => _presetOptions;

    /// <summary>
    /// 清单选中项。自定义档不在可选项里 → getter 返回 null（列表无选中）；setter 忽略 null
    /// （ItemsSource 替换时 ListBox 会短暂清空选中，不能把它当成 "清掉筛选"）。
    /// </summary>
    public TimeRangeOption? SelectedPreset
    {
        get => FilterState.TimeRange.IsCustom ? null : FilterState.TimeRange;
        set
        {
            if (value is null || value.IsCustom)
            {
                return;
            }

            FilterState.TimeRange = value;
        }
    }

    /// <summary>当前是否生效自定义档（底部入口高亮）。</summary>
    public bool IsCustomActive => FilterState.IsCustomRange;

    /// <summary>底部入口是否带区间副行（仅自定义档生效且有任一端时）。</summary>
    public bool HasCustomEntrySummary =>
        IsCustomActive && (FilterState.CustomFromDate is not null || FilterState.CustomToDate is not null);

    /// <summary>底部入口的区间副行（自定义档生效时显示当前窗口）。</summary>
    public string CustomEntrySummary =>
        HasCustomEntrySummary
            ? FormatSummary(FilterState.CustomFromDate?.Date, FilterState.CustomToDate?.Date)
            : string.Empty;

    /// <summary>自定义面板是否展开（drill-in）。关闭/返回/应用后回到档位清单。</summary>
    [ObservableProperty]
    private bool _isCustomPanelOpen;

    /// <summary>开始日期输入框文本（ISO 优先，其次当前区域短日期）。</summary>
    [ObservableProperty]
    private string _draftFromText = string.Empty;

    /// <summary>结束日期输入框文本（语义同 <see cref="DraftFromText"/>）。</summary>
    [ObservableProperty]
    private string _draftToText = string.Empty;

    /// <summary>是否展示校验错误（失焦或点应用后才显示，避免打字途中提前报错）。</summary>
    [ObservableProperty]
    private bool _showValidation;

    /// <summary>时间轴条形桶（按非时间筛选聚合；空 = 无数据态）。</summary>
    [ObservableProperty]
    private IReadOnlyList<TimelineBar> _timelineBars = [];

    /// <summary>时间轴可视域起始日（已在数据范围外按草稿端点适度扩展）。</summary>
    [ObservableProperty]
    private DateTime? _timelineDomainStart;

    /// <summary>时间轴可视域结束日。</summary>
    [ObservableProperty]
    private DateTime? _timelineDomainEnd;

    /// <summary>时间轴聚合粒度（跨度 &gt;366 天按周、&gt;730 天按月）。</summary>
    [ObservableProperty]
    private TimelineGranularity _timelineBucketUnit = TimelineGranularity.Day;

    /// <summary>时间轴数据加载中（顶部显示加载文案，保留上一轮条形）。</summary>
    [ObservableProperty]
    private bool _isTimelineLoading;

    /// <summary>数据密度时间轴是否可用（注入查询服务即显示；隔离测试/分享海报不注入时隐藏）。</summary>
    public bool IsTimelineAvailable => _usageQuery is not null;

    /// <summary>草稿起始日（日历/输入框的共同数据源；null = 不设该端界限）。</summary>
    public DateTime? DraftFromDate => _draftFromDate;

    /// <summary>草稿结束日（含）。</summary>
    public DateTime? DraftToDate => _draftToDate;

    /// <summary>面板顶部区间摘要（「2026-11-12 – 2026-12-07 · 26 天」；未选端显示 …）。</summary>
    public string DraftSummary => FormatSummary(_draftFromDate, _draftToDate);

    /// <summary>快捷跨度按钮文案（格式键按天填充；语言切换时随全量广播刷新）。</summary>
    public string QuickSpan7Label => FormatQuickSpanLabel(7);

    /// <summary>快捷跨度按钮文案（+30 天）。</summary>
    public string QuickSpan30Label => FormatQuickSpanLabel(30);

    /// <summary>快捷跨度按钮文案（+90 天）。</summary>
    public string QuickSpan90Label => FormatQuickSpanLabel(90);

    /// <summary>快捷跨度按钮的无障碍说明（+7 天）。</summary>
    public string QuickSpan7Help => FormatQuickSpanHelp(7);

    /// <summary>快捷跨度按钮的无障碍说明（+30 天）。</summary>
    public string QuickSpan30Help => FormatQuickSpanHelp(30);

    /// <summary>快捷跨度按钮的无障碍说明（+90 天）。</summary>
    public string QuickSpan90Help => FormatQuickSpanHelp(90);

    /// <summary>就地校验文案（仅在 <see cref="ShowValidation"/> 为真时显示）。</summary>
    public string ValidationMessage
    {
        get
        {
            if (_fromParseFailed || _toParseFailed)
            {
                return Translations.Instance.TimeRangeCustomInvalidDate;
            }

            if (_draftFromDate is { } from && _draftToDate is { } to && from.Date > to.Date)
            {
                return Translations.Instance.TimeRangeCustomStartAfterEnd;
            }

            return string.Empty;
        }
    }

    /// <summary>是否显示校验文案。</summary>
    public bool HasValidationError => ShowValidation && ValidationMessage.Length > 0;

    /// <summary>「应用」可用性：日期文本可解析、起止有序、至少填了一端。</summary>
    public bool CanApplyCustom =>
        !_fromParseFailed
        && !_toParseFailed
        && !(_draftFromDate is { } from && _draftToDate is { } to && from.Date > to.Date)
        && (_draftFromDate is not null || _draftToDate is not null);

    /// <summary>草稿区间变化（日历同步用；拖动日历或输入合法日期都会发）。</summary>
    public event EventHandler? DraftRangeChanged;

    /// <summary>进入自定义面板：按当前筛选预填草稿（自定义档沿用已存日期；常规档取其实际窗口；
    /// 全部时间无端点时回落最近 7 天）。</summary>
    [RelayCommand]
    private void OpenCustomPanel()
    {
        PrefillDraft();
        ShowValidation = false;
        IsCustomPanelOpen = true;
        if (_usageQuery is not null)
        {
            _ = EnsureTimelineLoadedAsync();
        }
    }

    /// <summary>面板返回档位清单（丢弃草稿，不改变筛选）。</summary>
    [RelayCommand]
    private void BackToPresetList() => ResetCustomPanel();

    /// <summary>
    /// 提交草稿：校验通过时原子应用并收起面板。返回 false 表示校验未通过（已置
    /// <see cref="ShowValidation"/>，调用侧保持弹层打开）。
    /// </summary>
    public bool TryApplyCustom()
    {
        ShowValidation = true;
        if (!CanApplyCustom)
        {
            return false;
        }

        DateTimeOffset? from = _draftFromDate is { } f
            ? new DateTimeOffset(DateOnly.FromDateTime(f).ToDateTime(TimeOnly.MinValue))
            : null;
        DateTimeOffset? to = _draftToDate is { } t
            ? new DateTimeOffset(DateOnly.FromDateTime(t).ToDateTime(TimeOnly.MinValue))
            : null;

        FilterState.ApplyCustomRange(from, to);
        IsCustomPanelOpen = false;
        return true;
    }

    /// <summary>收起面板并丢弃草稿（点层外 / 取消 / 应用后复位）。在途密度查询一并取消/过代，
    /// 关闭后到达的旧响应不会写进共享实例（顶栏与海报弹窗复用同一 VM）。</summary>
    public void ResetCustomPanel()
    {
        CancelTimelineLoad();
        IsCustomPanelOpen = false;
        ShowValidation = false;
        _fromParseFailed = false;
        _toParseFailed = false;
        _draftFromDate = null;
        _draftToDate = null;

        _syncingDraftText = true;
        DraftFromText = string.Empty;
        DraftToText = string.Empty;
        _syncingDraftText = false;
        NotifyDraftDerived();
    }

    /// <summary>取消在途密度查询并推进代号：即使底层忽略取消令牌，晚到的响应也会被丢弃。</summary>
    private void CancelTimelineLoad()
    {
        if (_usageQuery is null)
        {
            return;
        }

        _timelineCts?.Cancel();
        _timelineCts = null;
        _timelineGeneration++;
        _timelineLoadTask = null;
        _timelineInFlightSignature = null;
        IsTimelineLoading = false;
    }

    /// <summary>失焦时调：此后校验文案才出现。</summary>
    public void ShowDraftValidation() => ShowValidation = true;

    /// <summary>
    /// 日历选中变化 → 草稿。Avalonia Calendar 的 SingleRange 在第一次点击时只有一天
    /// （视作单日区间），第二次点击补齐；多选防御性取首尾。
    /// </summary>
    public void SetDraftFromCalendar(IReadOnlyList<DateTime> dates)
    {
        if (dates.Count == 0)
        {
            return;
        }

        var ordered = dates.Select(d => d.Date).OrderBy(d => d).ToList();
        var from = ordered[0];
        var to = ordered[^1];
        SetDraftDates(from, to, updateTexts: true);
    }

    /// <summary>
    /// 时间轴手柄/键盘 → 草稿。只写草稿（同步文本框与日历），不触发任何查询、不切档；
    /// 起止按天吸附且有序（控制侧已收口，这里防御性再排一次）。
    /// </summary>
    public void SetDraftFromTimeline(DateTime from, DateTime to)
    {
        var start = from.Date;
        var end = to.Date;
        if (start > end)
        {
            (start, end) = (end, start);
        }

        if (_draftFromDate == start && _draftToDate == end)
        {
            return;
        }

        SetDraftDates(start, end, updateTexts: true);
    }

    /// <summary>
    /// 快捷跨度可用性：以当前草稿起点为锚，起点为空（或不可解析）时禁用。
    /// </summary>
    public bool CanExtendSpan => _draftFromDate is not null;

    /// <summary>快捷跨度 +7 天（含端点，终点 = 起点 + 6）。</summary>
    [RelayCommand(CanExecute = nameof(CanExtendSpan))]
    private void ExtendSpan7() => ExtendSpanTo(7);

    /// <summary>快捷跨度 +30 天（含端点，终点 = 起点 + 29）。</summary>
    [RelayCommand(CanExecute = nameof(CanExtendSpan))]
    private void ExtendSpan30() => ExtendSpanTo(30);

    /// <summary>快捷跨度 +90 天（含端点，终点 = 起点 + 89）。</summary>
    [RelayCommand(CanExecute = nameof(CanExtendSpan))]
    private void ExtendSpan90() => ExtendSpanTo(90);

    /// <summary>
    /// 只改草稿：起点保持不变，终点设为 起点 + N - 1（含端点）；文本框、双月日历与时间轴
    /// 经 <see cref="DraftRangeChanged"/> 同步。不查库、不切档，应用仍由「应用」原子提交。
    /// 终点越过 DateTime 上界时夹到 <see cref="DateTime.MaxValue"/>（不抛越界异常）。
    /// </summary>
    private void ExtendSpanTo(int days)
    {
        if (_draftFromDate is not { } start)
        {
            return;
        }

        SetDraftDates(start.Date, AddDaysClamped(start.Date, days - 1), updateTexts: true);
    }

    /// <summary>
    /// 确保时间轴数据已按当前非时间筛选加载：签名未变直接复用缓存；同签名的加载中请求共享等待；
    /// 否则取消旧请求并按代加载。面板未展开时为 no-op（下次打开再查）。
    /// </summary>
    public async Task EnsureTimelineLoadedAsync()
    {
        if (_usageQuery is null || !IsCustomPanelOpen)
        {
            return;
        }

        var signature = BuildTimelineSignature();
        if (_timelineLoadedSignature == signature)
        {
            RebuildTimeline();
            return;
        }

        if (_timelineLoadTask is { } inFlight && _timelineInFlightSignature == signature)
        {
            await inFlight.ConfigureAwait(true);
            return;
        }

        await StartTimelineLoadAsync(signature).ConfigureAwait(true);
    }

    /// <summary>弹层打开时刷新派生展示（清单选中项 / 入口高亮 / 区间副行）。</summary>
    public void RefreshForOpen()
    {
        OnPropertyChanged(nameof(SelectedPreset));
        OnPropertyChanged(nameof(IsCustomActive));
        OnPropertyChanged(nameof(HasCustomEntrySummary));
        OnPropertyChanged(nameof(CustomEntrySummary));
    }

    private void PrefillDraft()
    {
        if (FilterState.IsCustomRange)
        {
            SetDraftDates(FilterState.CustomFromDate?.Date, FilterState.CustomToDate?.Date, updateTexts: true);
            return;
        }

        // 常规档取其实际窗口（含今天收口/日历对齐），用户从当前视角继续微调。
        var query = GlobalFilterMapper.Build(FilterState);
        var from = UsageQueryFilter.ParseDay(query.FromDay)?.ToDateTime(TimeOnly.MinValue);
        var to = UsageQueryFilter.ParseDay(query.ToDay)?.ToDateTime(TimeOnly.MinValue);
        if (from is null && to is null)
        {
            // 全部时间没有端点：回落默认档的最近 7 天，避免空白面板。
            var today = DateTime.Today;
            from = today.AddDays(-6);
            to = today;
        }

        SetDraftDates(from, to, updateTexts: true);
    }

    private void SetDraftDates(DateTime? from, DateTime? to, bool updateTexts)
    {
        _draftFromDate = from?.Date;
        _draftToDate = to?.Date;
        _fromParseFailed = false;
        _toParseFailed = false;

        if (updateTexts)
        {
            _syncingDraftText = true;
            DraftFromText = _draftFromDate is { } f ? FormatIso(f) : string.Empty;
            DraftToText = _draftToDate is { } t ? FormatIso(t) : string.Empty;
            _syncingDraftText = false;
        }

        NotifyDraftDerived();
        DraftRangeChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnDraftFromTextChanged(string value)
    {
        if (_syncingDraftText)
        {
            return;
        }

        if (ApplyDraftText(value, isFrom: true))
        {
            DraftRangeChanged?.Invoke(this, EventArgs.Empty);
        }

        NotifyDraftDerived();
    }

    partial void OnDraftToTextChanged(string value)
    {
        if (_syncingDraftText)
        {
            return;
        }

        if (ApplyDraftText(value, isFrom: false))
        {
            DraftRangeChanged?.Invoke(this, EventArgs.Empty);
        }

        NotifyDraftDerived();
    }

    partial void OnShowValidationChanged(bool value) => OnPropertyChanged(nameof(HasValidationError));

    /// <summary>输入文本落位：空 = 不设界；可解析 = 更新日期；不可解析 = 标记失败但保留上一有效日期
    /// （打字途中的半截日期不把日历/摘要清掉）。返回日期是否真的变化。</summary>
    private bool ApplyDraftText(string? text, bool isFrom)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            if (isFrom)
            {
                _fromParseFailed = false;
                var changed = _draftFromDate is not null;
                _draftFromDate = null;
                return changed;
            }

            _toParseFailed = false;
            var changedTo = _draftToDate is not null;
            _draftToDate = null;
            return changedTo;
        }

        if (TryParseDate(text, out var parsed))
        {
            if (isFrom)
            {
                _fromParseFailed = false;
                var changed = _draftFromDate != parsed;
                _draftFromDate = parsed;
                return changed;
            }

            _toParseFailed = false;
            var changedTo = _draftToDate != parsed;
            _draftToDate = parsed;
            return changedTo;
        }

        if (isFrom)
        {
            _fromParseFailed = true;
        }
        else
        {
            _toParseFailed = true;
        }

        return false;
    }

    private static bool TryParseDate(string text, out DateTime date)
    {
        var trimmed = text.Trim();
        if (DateTime.TryParseExact(
                trimmed, IsoDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
        {
            date = date.Date;
            return true;
        }

        // 宽进：也接受当前语言的短日期（用户从别处粘贴的日期格式）。
        if (DateTime.TryParse(trimmed, CultureInfo.CurrentCulture, DateTimeStyles.None, out date))
        {
            date = date.Date;
            return true;
        }

        return false;
    }

    private static string FormatIso(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>按天移动并夹到 DateTime 边界，避免快捷跨度在 9999-12-31 附近抛越界异常。</summary>
    private static DateTime AddDaysClamped(DateTime date, int days)
    {
        var ticks = date.Ticks + ((long)days * TimeSpan.TicksPerDay);
        if (ticks > DateTime.MaxValue.Ticks)
        {
            return DateTime.MaxValue.Date;
        }

        if (ticks < DateTime.MinValue.Ticks)
        {
            return DateTime.MinValue.Date;
        }

        return new DateTime(ticks).Date;
    }

    private static string FormatQuickSpanLabel(int days) =>
        string.Format(Translations.Instance.TimeRangeQuickSpanFormat, days);

    private static string FormatQuickSpanHelp(int days) =>
        string.Format(Translations.Instance.TimeRangeQuickSpanHelpFormat, days);

    private static string FormatSummary(DateTime? from, DateTime? to)
    {
        var fromText = from is { } f ? f.ToString("d", CultureInfo.CurrentCulture) : "…";
        var toText = to is { } t ? t.ToString("d", CultureInfo.CurrentCulture) : "…";
        var summary = string.Format(Translations.Instance.TimeRangeCustomSummaryFormat, fromText, toText);

        if (from is { } start && to is { } end && start.Date <= end.Date)
        {
            var days = (end.Date - start.Date).Days + 1;
            summary += " · " + string.Format(Translations.Instance.TimeRangeCustomDaysFormat, days);
        }

        return summary;
    }

    private void NotifyDraftDerived()
    {
        OnPropertyChanged(nameof(DraftFromDate));
        OnPropertyChanged(nameof(DraftToDate));
        OnPropertyChanged(nameof(DraftSummary));
        OnPropertyChanged(nameof(ValidationMessage));
        OnPropertyChanged(nameof(HasValidationError));
        OnPropertyChanged(nameof(CanApplyCustom));
        OnPropertyChanged(nameof(CanExtendSpan));

        // 快捷跨度以草稿起点为锚：起点出现/清空时按钮可用性随之变化。
        ExtendSpan7Command.NotifyCanExecuteChanged();
        ExtendSpan30Command.NotifyCanExecuteChanged();
        ExtendSpan90Command.NotifyCanExecuteChanged();

        // 输入框/日历改动也刷新时间轴选区（草稿端点在数据范围外时适度扩域，不重新查库）。
        RebuildTimeline();
    }

    // ── 数据密度时间轴（P2）──────────────────────────────────────────────────────────

    /// <summary>非时间筛选签名：Agent/Model/Project/Device/Host（Device 取 A12 收口后的查询值）。
    /// 时间维度有意不入签名——时间轴永远展示"不限时间"的密度，筛选变化才失效缓存。</summary>
    private string BuildTimelineSignature()
    {
        var query = GlobalFilterMapper.Build(FilterState);
        static string Part(string? value) => value is null ? "\u0000" : value;
        return string.Join("\u001F", Part(query.Agent), Part(query.Model), Part(query.Project), Part(query.Device), Part(query.Host));
    }

    /// <summary>时间轴查询：沿用当前各维度筛选，时间双端无界（只要实际有数据的日期）。</summary>
    private UsageQueryFilter BuildTimelineQuery()
    {
        var query = GlobalFilterMapper.Build(FilterState);
        return new UsageQueryFilter
        {
            FromDay = null,
            ToDay = null,
            Agent = query.Agent,
            Model = query.Model,
            Project = query.Project,
            Device = query.Device,
            Host = query.Host,
        };
    }

    private async Task StartTimelineLoadAsync(string signature)
    {
        _timelineCts?.Cancel();
        var cts = new CancellationTokenSource();
        _timelineCts = cts;

        var generation = ++_timelineGeneration;
        _timelineInFlightSignature = signature;
        IsTimelineLoading = true;

        var task = LoadTimelineCoreAsync(signature, generation, cts.Token);
        _timelineLoadTask = task;
        try
        {
            await task.ConfigureAwait(true);
        }
        finally
        {
            // 任务已结束（成功/失败/取消）才释放 CTS：取消路径由本任务自己的 finally 收尾，
            // 不会在查询仍持有令牌时提前 Dispose。
            cts.Dispose();
            if (ReferenceEquals(_timelineCts, cts))
            {
                _timelineCts = null;
            }

            if (generation == _timelineGeneration)
            {
                IsTimelineLoading = false;
                _timelineLoadTask = null;
                _timelineInFlightSignature = null;
            }
        }
    }

    private async Task LoadTimelineCoreAsync(string signature, int generation, CancellationToken ct)
    {
        try
        {
            var points = await _usageQuery!.GetDailySeriesAsync(BuildTimelineQuery(), ct).ConfigureAwait(true);
            if (generation != _timelineGeneration || ct.IsCancellationRequested)
            {
                return;
            }

            // 加载期间筛选可能已变：结果只属于旧签名，丢弃（筛选变更处理器已发起新一轮）。
            if (signature != BuildTimelineSignature())
            {
                return;
            }

            ApplyTimelineData(points);
            _timelineLoadedSignature = signature;
        }
        catch (OperationCanceledException)
        {
            // 被新请求取消：旧结果丢弃。
        }
        catch (Exception ex)
        {
            if (generation == _timelineGeneration)
            {
                // 读取失败保留上一轮成功条形（stale-while-revalidate）；首次加载失败自然保持空态。
                // 不把异常伪装成“无数据”，也不弹错/冒泡——面板其余路径照常可用。
                Console.Error.WriteLine($"[Tokenmetry] 时间轴数据加载失败：{ex.Message}");
            }
        }
    }

    private void ApplyTimelineData(IReadOnlyList<DailyUsagePoint> points)
    {
        var days = new List<DateOnly>(points.Count);
        var values = new Dictionary<DateOnly, TimelineDayValue>(points.Count);
        foreach (var point in points)
        {
            if (UsageQueryFilter.ParseDay(point.Day) is not { } day)
            {
                continue;
            }

            if (values.TryGetValue(day, out var existing))
            {
                values[day] = new TimelineDayValue(existing.Tokens + point.TotalTokens, existing.HasData || point.HasData);
            }
            else
            {
                values[day] = new TimelineDayValue(point.TotalTokens, point.HasData);
                days.Add(day);
            }
        }

        days.Sort();
        _timelineDataDays = [.. days];
        _timelineDayValues = values;
        RebuildTimeline();
    }

    /// <summary>由缓存的数据日 + 当前草稿端点重算可视域与条形桶（纯内存，随草稿/数据变化刷新）。</summary>
    private void RebuildTimeline()
    {
        if (_timelineDataDays.Length == 0)
        {
            TimelineBars = [];
            TimelineDomainStart = null;
            TimelineDomainEnd = null;
            TimelineBucketUnit = TimelineGranularity.Day;
            return;
        }

        var dataMin = _timelineDataDays[0];
        var dataMax = _timelineDataDays[^1];
        var domainStart = dataMin;
        var domainEnd = dataMax;

        // 草稿端点落在数据范围外时适度扩域（最多 10 年），让手柄始终有可见落点；
        // 超出这一余量的极端输入按边界收口（日期输入框/日历仍是精确路径）。
        var slack = UsageQueryFilter.MaxDailySeriesDays - 1;
        if (_draftFromDate is { } from && DateOnly.FromDateTime(from) < dataMin)
        {
            var candidate = DateOnly.FromDateTime(from);
            domainStart = candidate >= dataMin.AddDays(-slack) ? candidate : dataMin.AddDays(-slack);
        }

        if (_draftToDate is { } to && DateOnly.FromDateTime(to) > dataMax)
        {
            var candidate = DateOnly.FromDateTime(to);
            domainEnd = candidate <= dataMax.AddDays(slack) ? candidate : dataMax.AddDays(slack);
        }

        var spanDays = domainEnd.DayNumber - domainStart.DayNumber + 1;
        var bucketUnit = spanDays > 730
            ? TimelineGranularity.Month
            : spanDays > 366
                ? TimelineGranularity.Week
                : TimelineGranularity.Day;

        TimelineBucketUnit = bucketUnit;
        TimelineDomainStart = domainStart.ToDateTime(TimeOnly.MinValue);
        TimelineDomainEnd = domainEnd.ToDateTime(TimeOnly.MinValue);
        TimelineBars = BuildTimelineBars(domainStart, domainEnd, bucketUnit);
    }

    /// <summary>
    /// 按桶起点把数据日归并（O(数据日)），再按可视域顺序输出桶（O(桶数)）：
    /// 周桶锚定周一、月桶按自然月；首尾桶按可视域裁剪，跨年/闰日由 DateOnly 日历运算保证。
    /// </summary>
    private IReadOnlyList<TimelineBar> BuildTimelineBars(DateOnly domainStart, DateOnly domainEnd, TimelineGranularity unit)
    {
        var sums = new Dictionary<DateOnly, TimelineDayValue>();
        foreach (var day in _timelineDataDays)
        {
            if (day < domainStart || day > domainEnd)
            {
                continue;
            }

            var key = BucketStart(day, unit, domainStart);
            var value = _timelineDayValues[day];
            sums[key] = sums.TryGetValue(key, out var existing)
                ? new TimelineDayValue(existing.Tokens + value.Tokens, existing.HasData || value.HasData)
                : value;
        }

        var bars = new List<TimelineBar>();
        var cursor = domainStart;
        while (cursor <= domainEnd)
        {
            var bucketEnd = unit switch
            {
                TimelineGranularity.Day => cursor,
                TimelineGranularity.Week => cursor.AddDays(6 - DaysSinceMonday(cursor)),
                _ => new DateOnly(cursor.Year, cursor.Month, DateTime.DaysInMonth(cursor.Year, cursor.Month)),
            };
            if (bucketEnd > domainEnd)
            {
                bucketEnd = domainEnd;
            }

            var hasData = sums.TryGetValue(cursor, out var sum);
            bars.Add(new TimelineBar(cursor, bucketEnd, hasData ? sum.Tokens : 0, hasData && sum.HasData));
            cursor = bucketEnd.AddDays(1);
        }

        return bars;
    }

    private static DateOnly BucketStart(DateOnly day, TimelineGranularity unit, DateOnly domainStart) => unit switch
    {
        TimelineGranularity.Day => day,
        TimelineGranularity.Week => MaxDate(domainStart, day.AddDays(-DaysSinceMonday(day))),
        _ => MaxDate(domainStart, new DateOnly(day.Year, day.Month, 1)),
    };

    private static int DaysSinceMonday(DateOnly day) => ((int)day.DayOfWeek + 6) % 7;

    private static DateOnly MaxDate(DateOnly left, DateOnly right) => left >= right ? left : right;

    /// <summary>
    /// 失效密度快照（后台采集完成 / 非时间筛选变化）：清签名缓存；面板开着立即按当前筛选重查，
    /// 关着则下次打开再查——不在构造函数或弹层打开时发 I/O。调用方负责在 UI 线程执行
    /// （顶栏刷新路径已在 <c>RunOnUIThread</c> 内）。
    /// </summary>
    public void InvalidateTimelineSnapshot()
    {
        if (_usageQuery is null)
        {
            return;
        }

        _timelineLoadedSignature = null;
        if (IsCustomPanelOpen)
        {
            _ = StartTimelineLoadAsync(BuildTimelineSignature());
        }
    }

    private readonly record struct TimelineDayValue(long Tokens, bool HasData);

    private void RefreshPresetOptions()
    {
        _presetOptions = FilterState.TimeRangeOptions.Where(o => !o.IsCustom).ToList();
        OnPropertyChanged(nameof(PresetOptions));
    }

    private void OnFilterPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FilterStateService.TimeRangeOptions))
        {
            RefreshPresetOptions();
            return;
        }

        // 非时间筛选（影响时间轴密度）：缓存失效；面板展开时按新签名重查。
        // 时间维度有意不在此列——时间轴永远展示不限时间的密度。
        if (e.PropertyName is nameof(FilterStateService.Agent)
            or nameof(FilterStateService.Model)
            or nameof(FilterStateService.Project)
            or nameof(FilterStateService.Device)
            or nameof(FilterStateService.Host)
            or nameof(FilterStateService.IsSyncEnabled)
            or nameof(FilterStateService.LocalDeviceId))
        {
            InvalidateTimelineSnapshot();
            return;
        }

        if (e.PropertyName is nameof(FilterStateService.TimeRange)
            or nameof(FilterStateService.CustomFromDate)
            or nameof(FilterStateService.CustomToDate))
        {
            OnPropertyChanged(nameof(SelectedPreset));
            OnPropertyChanged(nameof(IsCustomActive));
            OnPropertyChanged(nameof(HasCustomEntrySummary));
            OnPropertyChanged(nameof(CustomEntrySummary));
            return;
        }

        if (string.IsNullOrEmpty(e.PropertyName))
        {
            // 全属性广播有两种来源：语言切换（筛选未变）与「重置全部」五维原子回落
            // （FilterStateService 单发空串避免五次重查）。只有非时间筛选签名真的变化时才失效
            // 密度快照——语言切换不得触发重查（TimeRangeTimelineViewModelTests 回归锁）。
            var signature = BuildTimelineSignature();
            if ((_timelineLoadedSignature is { } loaded && loaded != signature)
                || (_timelineInFlightSignature is { } inFlight && inFlight != signature)
                || (IsCustomPanelOpen && _timelineLoadedSignature is null))
            {
                InvalidateTimelineSnapshot();
            }

            // 选项 Label 自行刷新，这里补派生文案。
            OnPropertyChanged(nameof(DraftSummary));
            OnPropertyChanged(nameof(ValidationMessage));
            OnPropertyChanged(nameof(HasValidationError));
            OnPropertyChanged(nameof(CustomEntrySummary));
            OnPropertyChanged(nameof(QuickSpan7Label));
            OnPropertyChanged(nameof(QuickSpan30Label));
            OnPropertyChanged(nameof(QuickSpan90Label));
            OnPropertyChanged(nameof(QuickSpan7Help));
            OnPropertyChanged(nameof(QuickSpan30Help));
            OnPropertyChanged(nameof(QuickSpan90Help));
        }
    }

    /// <summary>
    /// 外壳 VM 释放时退订全局筛选并取消在途时间轴查询。页面/外壳重建后不留订阅与后台任务，
    /// 与 Translations 的弱引用形成双保险。
    /// </summary>
    public void Dispose()
    {
        FilterState.PropertyChanged -= OnFilterPropertyChanged;
        _timelineCts?.Cancel();
        _timelineCts?.Dispose();
        _timelineCts = null;
    }
}
