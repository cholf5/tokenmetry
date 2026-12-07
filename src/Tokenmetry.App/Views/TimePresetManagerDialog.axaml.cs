using Avalonia.Controls;
using Avalonia.Interactivity;
using Tokenmetry.App.Services;

namespace Tokenmetry.App.Views;

/// <summary>
/// 时间预设管理弹窗（B 方案）：列表 + 表单的视图宿主。所有增删改逻辑在
/// <see cref="ViewModels.TimePresetManagerViewModel"/>，代码后置只负责窗口生命周期。
/// 改动经服务即存，因此没有整窗“取消”——关闭即完成。
/// </summary>
public partial class TimePresetManagerDialog : Window
{
    public TimePresetManagerDialog()
    {
        InitializeComponent();
        WindowsCaptionTheme.Default.Attach(this);
    }

    private void OnDoneClick(object? sender, RoutedEventArgs e) => Close();
}
