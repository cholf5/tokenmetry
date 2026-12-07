using Avalonia.Controls;
using Avalonia.Interactivity;
using Tokenmetry.App.Services;
using Tokenmetry.App.ViewModels;
using Tokenmetry.App.Views;

namespace Tokenmetry.App.Controls;

/// <summary>
/// 顶栏时间范围选择器（D-020）视图：档名按钮 + Flyout 弹层。交互契约——选中常规档即收弹层
/// （选项绑定在 SelectionChanged 同步传播，见 OnRangeSelectionChanged）；选中「自定义」档
/// 保持弹层开（起止日期选择器就在弹层内，收掉便无从编辑）。选择/管理逻辑全在 VM；
/// 代码后置只做弹层生命周期与打开独立管理弹窗（选择面与管理面分离）。
/// </summary>
public partial class TimeRangePicker : UserControl
{
    public TimeRangePicker()
    {
        InitializeComponent();
    }

    private void OnRangeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && e.AddedItems[0] is TimeRangeOption { IsCustom: false })
        {
            RangeButton.Flyout?.Hide();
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
