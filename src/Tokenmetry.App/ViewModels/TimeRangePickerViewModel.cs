using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tokenmetry.App.Localization;
using Tokenmetry.App.Services;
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
public partial class TimeRangePickerViewModel : ViewModelBase
{
    private static readonly string[] IsoDateFormats = ["yyyy-MM-dd"];

    private readonly TimeRangePresetService? _presets;
    private IReadOnlyList<TimeRangeOption> _presetOptions = [];
    private DateTime? _draftFromDate;
    private DateTime? _draftToDate;
    private bool _fromParseFailed;
    private bool _toParseFailed;
    private bool _syncingDraftText;

    public TimeRangePickerViewModel(FilterStateService filters, TimeRangePresetService? presets)
    {
        FilterState = filters ?? throw new ArgumentNullException(nameof(filters));
        _presets = presets;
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

    /// <summary>草稿起始日（日历/输入框的共同数据源；null = 不设该端界限）。</summary>
    public DateTime? DraftFromDate => _draftFromDate;

    /// <summary>草稿结束日（含）。</summary>
    public DateTime? DraftToDate => _draftToDate;

    /// <summary>面板顶部区间摘要（「2026-11-12 – 2026-12-07 · 26 天」；未选端显示 …）。</summary>
    public string DraftSummary => FormatSummary(_draftFromDate, _draftToDate);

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

    /// <summary>收起面板并丢弃草稿（点层外 / 取消 / 应用后复位）。</summary>
    public void ResetCustomPanel()
    {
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
    }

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
            // 语言切换全属性广播：选项 Label 自行刷新，这里补派生文案。
            OnPropertyChanged(nameof(DraftSummary));
            OnPropertyChanged(nameof(ValidationMessage));
            OnPropertyChanged(nameof(HasValidationError));
            OnPropertyChanged(nameof(CustomEntrySummary));
        }
    }
}
