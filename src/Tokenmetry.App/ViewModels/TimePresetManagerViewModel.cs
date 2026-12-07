using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tokenmetry.App.Localization;
using Tokenmetry.App.Services;
using Tokenmetry.Core.Models;

namespace Tokenmetry.App.ViewModels;

/// <summary>管理弹窗“范围”下拉的语义种类（面向用户的七种具体范围，而不是 Kind×Offset 抽象参数）。</summary>
public enum TimePresetRangeKind
{
    Rolling,
    Today,
    Yesterday,
    ThisWeek,
    LastWeek,
    ThisMonth,
    LastMonth,
}

/// <summary>管理弹窗“范围”下拉项：Kind + 本地化标签。</summary>
public sealed record TimePresetRangeChoice(TimePresetRangeKind Kind, string Label);

/// <summary>管理弹窗左侧预设行：展示名 + 自动范围/解析日期摘要（用户名称是用户数据，不翻译）。</summary>
public sealed class TimePresetRow
{
    public TimePresetRow(TimeRangeOption option, DateOnly today)
    {
        Option = option;
        if (option.Spec is not { } spec)
        {
            Summary = option.AutoLabel;
            return;
        }

        var dates = $"{spec.FromDay(today):yyyy-MM-dd} – {spec.ToDay(today):yyyy-MM-dd}";
        Summary = option.HasUserName ? $"{option.AutoLabel} · {dates}" : dates;
    }

    public TimeRangeOption Option { get; }

    public string Id => Option.Id;

    public string DisplayName => Option.Label;

    public string Summary { get; }
}

/// <summary>
/// 时间预设管理弹窗（B 方案：选择面/管理面分离）。左侧列表只负责定位预设，右侧表单负责
/// 名称与范围编辑；新建/保存/删除都经 <see cref="TimeRangePresetService"/> 单点落盘。
/// 范围用七种具体选项而非 Kind×Offset×Days 抽象参数，并实时预览解析后的起止日期。
/// 删除需要二次点击（同一按钮变成确认文案），避免行内常驻垃圾桶图标。
/// </summary>
public partial class TimePresetManagerViewModel : ViewModelBase
{
    private readonly TimeRangePresetService _presets;
    private readonly FilterStateService? _filters;
    private bool _suppressSelection;

    [ObservableProperty]
    private TimePresetRow? _selectedRow;

    [ObservableProperty]
    private string _nameText = string.Empty;

    [ObservableProperty]
    private TimePresetRangeChoice? _selectedRange;

    [ObservableProperty]
    private string _rollingDaysText = "14";

    [ObservableProperty]
    private string? _errorText;

    [ObservableProperty]
    private bool _isNew = true;

    [ObservableProperty]
    private bool _isDeleteConfirming;

    public TimePresetManagerViewModel(TimeRangePresetService presets, FilterStateService? filters = null)
    {
        _presets = presets ?? throw new ArgumentNullException(nameof(presets));
        _filters = filters;

        RangeChoices =
        [
            new(TimePresetRangeKind.Rolling, Translations.Instance.TimePresetRangeRollingN),
            new(TimePresetRangeKind.Today, Translations.Instance.TimeRangeToday),
            new(TimePresetRangeKind.Yesterday, Translations.Instance.TimeRangeYesterday),
            new(TimePresetRangeKind.ThisWeek, Translations.Instance.TimeRangeThisWeek),
            new(TimePresetRangeKind.LastWeek, Translations.Instance.TimeRangeLastWeek),
            new(TimePresetRangeKind.ThisMonth, Translations.Instance.TimeRangeThisMonth),
            new(TimePresetRangeKind.LastMonth, Translations.Instance.TimeRangeLastMonth),
        ];
        SelectedRange = RangeChoices[0];

        RefreshRows(selectId: null);
        if (Rows.Count > 0)
        {
            SelectedRow = Rows[0];
        }
        else
        {
            BeginNew();
        }
    }

    /// <summary>左侧预设列表（按服务当前清单重建）。</summary>
    public ObservableCollection<TimePresetRow> Rows { get; } = [];

    /// <summary>范围下拉项（固定七种具体范围）。</summary>
    public IReadOnlyList<TimePresetRangeChoice> RangeChoices { get; }

    /// <summary>滚动天数输入是否可见。</summary>
    public bool IsRolling => SelectedRange?.Kind == TimePresetRangeKind.Rolling;

    /// <summary>当前是否有可删除的已保存预设。</summary>
    public bool CanDelete => !IsNew && SelectedRow is not null;

    /// <summary>删除按钮文案：第一次“删除”，第二次“再次点击确认删除”。</summary>
    public string DeleteLabel => IsDeleteConfirming
        ? Translations.Instance.TimePresetDeleteConfirm
        : Translations.Instance.TimePresetDelete;

    /// <summary>列表计数（3 / 6）。</summary>
    public string CountText => $"{Rows.Count} / {TimeRangePresetService.MaxPresets}";

    /// <summary>是否还能新建（上限内）。</summary>
    public bool CanCreate => Rows.Count < TimeRangePresetService.MaxPresets;

    /// <summary>空态提示。</summary>
    public bool IsEmpty => Rows.Count == 0;

    /// <summary>上限说明（新建按钮禁用时显示）。</summary>
    public string LimitHint => string.Format(Translations.Instance.TimePresetErrorLimit, TimeRangePresetService.MaxPresets);

    /// <summary>名称输入上限（与持久化模型共用常量）。</summary>
    public int NameMaxLength => RelativeRangePresetSetting.MaxNameLength;

    /// <summary>解析后的起止日期预览（无效输入显示破折号）。</summary>
    public string PreviewText
    {
        get
        {
            var spec = BuildSpec();
            if (spec is null || !spec.IsValid)
            {
                return "—";
            }

            var today = DateOnly.FromDateTime(DateTime.Today);
            return $"{spec.FromDay(today):yyyy-MM-dd} – {spec.ToDay(today):yyyy-MM-dd}";
        }
    }

    /// <summary>当前选中的范围是否已被内置档覆盖（保存会失败；提前用 muted 提示解释原因）。
    /// 编辑历史遗留的内置档等价预设、且范围未变时只改名称是允许的，不提示。</summary>
    public bool IsRangeBuiltIn
    {
        get
        {
            var spec = BuildSpec();
            if (spec is not { IsValid: true }
                || !TimeRangeOption.BuiltIns.Any(o => o.Spec?.DedupKey == spec.DedupKey))
            {
                return false;
            }

            return IsNew || SelectedRow?.Option.Spec?.DedupKey != spec.DedupKey;
        }
    }

    /// <summary>新建：清空名称，范围优先沿用当前筛选（仅当它可安全保存），否则最近 14 天。</summary>
    [RelayCommand]
    private void BeginNew()
    {
        if (!CanCreate)
        {
            ErrorText = LimitHint;
            return;
        }

        _suppressSelection = true;
        SelectedRow = null;
        _suppressSelection = false;

        IsNew = true;
        IsDeleteConfirming = false;
        ErrorText = null;
        NameText = string.Empty;
        ApplySpec(DefaultNewSpec());
    }

    /// <summary>保存当前编辑：新建调 TryAdd，编辑调 TryUpdate；错误就地显示，成功选中对应行。</summary>
    [RelayCommand]
    private void Save()
    {
        IsDeleteConfirming = false;
        ErrorText = null;
        var spec = BuildSpec();
        if (spec is null)
        {
            ErrorText = Translations.Instance.TimePresetErrorDays;
            return;
        }

        if (!spec.IsValid)
        {
            ErrorText = spec.Kind == RelativeRangeKind.RollingDays
                ? Translations.Instance.TimePresetErrorDays
                : Translations.Instance.TimePresetErrorInvalid;
            return;
        }

        string id;
        if (IsNew)
        {
            var error = _presets.TryAdd(spec, NameText, out var createdId);
            if (error is not null)
            {
                ErrorText = error;
                return;
            }

            if (createdId is null)
            {
                return;
            }

            id = createdId;
        }
        else
        {
            if (SelectedRow is null)
            {
                ErrorText = Translations.Instance.TimePresetErrorInvalid;
                return;
            }

            id = SelectedRow.Id;
            var error = _presets.TryUpdate(id, spec, NameText);
            if (error is not null)
            {
                ErrorText = error;
                return;
            }
        }

        IsNew = false;
        IsDeleteConfirming = false;
        RefreshRows(id);
    }

    /// <summary>删除已保存预设：第一次点击只进入确认态，第二次才真正删除。</summary>
    [RelayCommand]
    private void Delete()
    {
        if (IsNew || SelectedRow is not { } row)
        {
            return;
        }

        if (!IsDeleteConfirming)
        {
            IsDeleteConfirming = true;
            return;
        }

        _presets.Remove(row.Id);
        IsDeleteConfirming = false;
        ErrorText = null;
        RefreshRows(selectId: null);
        if (Rows.Count > 0)
        {
            SelectedRow = Rows[0];
        }
        else
        {
            BeginNew();
        }
    }

    partial void OnSelectedRowChanged(TimePresetRow? value)
    {
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(IsRangeBuiltIn));
        if (_suppressSelection || value is null)
        {
            return;
        }

        LoadEditor(value);
    }

    partial void OnSelectedRangeChanged(TimePresetRangeChoice? value)
    {
        OnPropertyChanged(nameof(IsRolling));
        OnPropertyChanged(nameof(PreviewText));
        OnPropertyChanged(nameof(IsRangeBuiltIn));
        ErrorText = null;
    }

    partial void OnRollingDaysTextChanged(string value)
    {
        OnPropertyChanged(nameof(PreviewText));
        OnPropertyChanged(nameof(IsRangeBuiltIn));
        ErrorText = null;
    }

    partial void OnNameTextChanged(string value) => ErrorText = null;

    partial void OnIsNewChanged(bool value) => OnPropertyChanged(nameof(CanDelete));

    partial void OnIsDeleteConfirmingChanged(bool value) => OnPropertyChanged(nameof(DeleteLabel));

    /// <summary>重建左侧行集合并按 Id 选中；selectId 为 null 时清空选中。</summary>
    private void RefreshRows(string? selectId)
    {
        _suppressSelection = true;
        Rows.Clear();
        var today = DateOnly.FromDateTime(DateTime.Today);
        foreach (var option in _presets.Presets)
        {
            Rows.Add(new TimePresetRow(option, today));
        }

        _suppressSelection = false;
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(CanCreate));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(LimitHint));
        SelectedRow = selectId is null ? null : Rows.FirstOrDefault(row => row.Id == selectId);
    }

    /// <summary>把已保存预设载入右侧表单。</summary>
    private void LoadEditor(TimePresetRow row)
    {
        var spec = row.Option.Spec ?? RelativeRangeSpec.Rolling(14);
        NameText = row.Option.UserName ?? string.Empty;
        ApplySpec(spec);
        IsNew = false;
        IsDeleteConfirming = false;
        ErrorText = null;
    }

    /// <summary>新建时的范围起值：当前筛选可安全保存则沿用，否则最近 14 天。</summary>
    private RelativeRangeSpec DefaultNewSpec()
    {
        var current = _filters?.TimeRange;
        if (current is { IsPreset: false, Spec: { IsValid: true } spec }
            && !TimeRangeOption.BuiltIns.Any(builtIn => builtIn.Spec?.DedupKey == spec.DedupKey))
        {
            return spec;
        }

        return RelativeRangeSpec.Rolling(14);
    }

    /// <summary>把范围投影到表单控件（下拉项 + 天数输入）。</summary>
    private void ApplySpec(RelativeRangeSpec spec)
    {
        SelectedRange = RangeChoices.FirstOrDefault(choice => choice.Kind == KindOf(spec)) ?? RangeChoices[0];
        RollingDaysText = spec.Days.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>表单 → 范围；滚动天数非法时返回 null。</summary>
    private RelativeRangeSpec? BuildSpec() => SelectedRange?.Kind switch
    {
        TimePresetRangeKind.Rolling => int.TryParse(
            RollingDaysText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var days)
            ? RelativeRangeSpec.Rolling(days)
            : null,
        TimePresetRangeKind.Today => RelativeRangeSpec.SingleDay(0),
        TimePresetRangeKind.Yesterday => RelativeRangeSpec.SingleDay(-1),
        TimePresetRangeKind.ThisWeek => RelativeRangeSpec.Week(0),
        TimePresetRangeKind.LastWeek => RelativeRangeSpec.Week(-1),
        TimePresetRangeKind.ThisMonth => RelativeRangeSpec.Month(0),
        TimePresetRangeKind.LastMonth => RelativeRangeSpec.Month(-1),
        _ => null,
    };

    private static TimePresetRangeKind KindOf(RelativeRangeSpec spec) => spec.Kind switch
    {
        RelativeRangeKind.RollingDays => TimePresetRangeKind.Rolling,
        RelativeRangeKind.SingleDay => spec.Offset == -1 ? TimePresetRangeKind.Yesterday : TimePresetRangeKind.Today,
        RelativeRangeKind.Week => spec.Offset == -1 ? TimePresetRangeKind.LastWeek : TimePresetRangeKind.ThisWeek,
        RelativeRangeKind.Month => spec.Offset == -1 ? TimePresetRangeKind.LastMonth : TimePresetRangeKind.ThisMonth,
        _ => TimePresetRangeKind.Rolling,
    };
}
