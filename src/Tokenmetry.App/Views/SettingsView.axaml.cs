using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Tokenmetry.App.ViewModels;

namespace Tokenmetry.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// 「复制升级命令」（I-056）：只把 <c>scripts/deploy-relay.sh &lt;user@host&gt;</c> 写进剪贴板，
    /// 不做任何执行/远程调用——中继是用户自建服务，客户端没有升级通道。
    /// </summary>
    private async void CopyRelayUpgradeCommand_Click(object? sender, RoutedEventArgs e)
    {
        // TopLevel/Clipboard 的获取也可能在无显示服务器/平台受限时抛异常——一并兜住，
        // 命令文本本身可选中复制，静默失败不影响用户。
        try
        {
            if (DataContext is not SettingsViewModel viewModel
                || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            {
                return;
            }

            await clipboard.SetTextAsync(viewModel.RelayUpgradeCommandText);
        }
        catch
        {
            // 剪贴板不可用时保持静默。
        }
    }
}
