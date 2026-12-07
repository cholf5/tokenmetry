using System;
using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Tokenmetry.App.Services;
using Tokenmetry.App.ViewModels;
using Tokenmetry.App.Views;

namespace Tokenmetry.App.Controls;

/// <summary>
/// 顶栏时间范围选择器（D-020）视图：档名按钮 + Flyout 弹层，弹层内两个状态——
/// 档位清单 / 自定义范围 drill-in 面板。选择与草稿逻辑全在 VM；代码后置只做三件事：
/// 弹层生命周期（选中常规档收层、关闭时丢弃草稿）、Avalonia Calendar 与 VM 草稿的双向同步
/// （SelectedDates 是集合，不是可直接绑定的两个属性）、打开独立管理弹窗。
/// </summary>
public partial class TimeRangePicker : UserControl
{
    private TimeRangePickerViewModel? _vm;
    private bool _syncingCalendar;
    private bool _updatingFromCalendar;

    public TimeRangePicker()
    {
        InitializeComponent();
        RangeTimeline.RangeChanged += OnTimelineRangeChanged;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
            _vm.DraftRangeChanged -= OnDraftRangeChanged;
        }

        base.OnDataContextChanged(e);

        _vm = DataContext as TimeRangePickerViewModel;
        if (_vm is not null)
        {
            _vm.PropertyChanged += OnViewModelPropertyChanged;
            _vm.DraftRangeChanged += OnDraftRangeChanged;
        }
    }

    /// <summary>选中常规档即收弹层（选项绑定在 SelectionChanged 同步传播）。自定义入口不是
    /// ListBox 项，不会走到这里；点它只展开面板、不切档。</summary>
    private void OnRangeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && e.AddedItems[0] is TimeRangeOption { IsCustom: false })
        {
            RangeButton.Flyout?.Hide();
        }
    }

    private void OnFlyoutOpened(object? sender, EventArgs e)
    {
        if (DataContext is TimeRangePickerViewModel vm)
        {
            vm.RefreshForOpen();
        }
    }

    /// <summary>点层外/切换档位关闭弹层：丢弃未应用的草稿，下次打开回到档位清单。</summary>
    private void OnFlyoutClosed(object? sender, EventArgs e)
    {
        _vm?.ResetCustomPanel();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TimeRangePickerViewModel.IsCustomPanelOpen)
            || _vm is not { IsCustomPanelOpen: true })
        {
            return;
        }

        // 面板刚展开：把预填草稿同步到日历，并把焦点放到开始日期（可直接键入）。
        SyncCalendarToDraft();
        Dispatcher.UIThread.Post(() => CustomFromBox.Focus());
    }

    private void OnDraftRangeChanged(object? sender, EventArgs e)
    {
        // 日历点击 → VM → 再同步回日历会打断 Calendar 的「第一次点起点、第二次点终点」
        // 内部状态；来自日历的变更不再回写日历（日历自己已经选中了这一段）。
        if (_updatingFromCalendar)
        {
            return;
        }

        SyncCalendarToDraft();
    }

    /// <summary>草稿 → Calendar.SelectedDates。SingleRange 下必须 AddRange（逐项 Add 会清掉前一项）；
    /// 起止倒置时按有序区间展示，校验文案仍由 VM 如实报错。</summary>
    private void SyncCalendarToDraft()
    {
        if (_vm is null)
        {
            return;
        }

        _syncingCalendar = true;
        try
        {
            RangeCalendar.SelectedDates.Clear();

            var from = _vm.DraftFromDate;
            var to = _vm.DraftToDate;
            if (from is { } f && to is { } t)
            {
                var start = f <= t ? f : t;
                var end = f <= t ? t : f;
                RangeCalendar.SelectedDates.AddRange(start, end);
                RangeCalendar.DisplayDate = start;
            }
            else if (from is { } onlyFrom)
            {
                RangeCalendar.SelectedDates.AddRange(onlyFrom, onlyFrom);
                RangeCalendar.DisplayDate = onlyFrom;
            }
            else if (to is { } onlyTo)
            {
                RangeCalendar.SelectedDates.AddRange(onlyTo, onlyTo);
                RangeCalendar.DisplayDate = onlyTo;
            }
            else
            {
                RangeCalendar.DisplayDate = DateTime.Today;
            }
        }
        finally
        {
            _syncingCalendar = false;
        }
    }

    private void OnCalendarDatesChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingCalendar || _vm is null)
        {
            return;
        }

        _updatingFromCalendar = true;
        try
        {
            _vm.SetDraftFromCalendar(RangeCalendar.SelectedDates.ToList());
        }
        finally
        {
            _updatingFromCalendar = false;
        }
    }

    private void OnDraftFieldLostFocus(object? sender, RoutedEventArgs e) => _vm?.ShowDraftValidation();

    /// <summary>时间轴拖动/键盘 → 草稿（只改草稿文本与日历，不查库、不切档）。</summary>
    private void OnTimelineRangeChanged(object? sender, DateRangeTimelineRangeChangedEventArgs e)
        => _vm?.SetDraftFromTimeline(e.Start, e.End);

    private void OnCustomApplyClick(object? sender, RoutedEventArgs e)
    {
        if (_vm?.TryApplyCustom() == true)
        {
            RangeButton.Flyout?.Hide();
        }
    }

    private void OnCustomCancelClick(object? sender, RoutedEventArgs e)
    {
        _vm?.ResetCustomPanel();
        RangeButton.Flyout?.Hide();
    }

    /// <summary>面板内键盘收口：Esc 丢弃草稿返回清单，Enter 提交（按钮之外的可达路径）。</summary>
    private void OnCustomPanelKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is not { IsCustomPanelOpen: true })
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            _vm.ResetCustomPanel();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _vm.TryApplyCustom())
        {
            RangeButton.Flyout?.Hide();
            e.Handled = true;
        }
    }

    /// <summary>打开预设管理弹窗；预设服务未注入（隔离测试）或找不到宿主窗口时静默不动作。</summary>
    private async void OnManagePresetsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TimeRangePickerViewModel vm || vm.PresetService is not { } presets)
        {
            return;
        }

        RangeButton.Flyout?.Hide();
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        var dialog = new TimePresetManagerDialog
        {
            DataContext = new TimePresetManagerViewModel(presets, vm.FilterState),
        };
        await dialog.ShowDialog(owner);
    }
}
