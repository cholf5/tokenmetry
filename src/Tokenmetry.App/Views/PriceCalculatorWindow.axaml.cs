using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Tokenmetry.App.Services;
using Tokenmetry.App.ViewModels;

namespace Tokenmetry.App.Views;

/// <summary>
/// 模型计价器（I-CALC）：独立工具窗口，与统计零关系。Esc 关闭（工具窗语义；预设命名行打开时
/// 先取消命名行）；预设命名框 Enter 保存。生命周期由 <see cref="Services.PriceCalculatorLauncher"/>
/// 接管（单例激活 / 关窗即弃重建）。
/// </summary>
public partial class PriceCalculatorWindow : Window
{
    private DispatcherTimer? _copyResetTimer;

    public PriceCalculatorWindow()
    {
        InitializeComponent();
        // D-026：Windows 原生标题栏跟随应用明暗（同 MainWindow / SharePosterDialog）。
        WindowsCaptionTheme.Default.Attach(this);
        // ToolTip 失活守卫：工具窗失活/关窗时把悬浮 Tip 收掉，别压在别的 App 前（同 MainWindow）。
        ToolTipDeactivationGuard.Attach(this);
        KeyDown += (_, e) =>
        {
            if (DataContext is not PriceCalculatorViewModel viewModel)
            {
                if (e.Key == Key.Escape)
                {
                    Close();
                }

                return;
            }

            if (e.Key == Key.Escape)
            {
                if (viewModel.IsSavePresetOpen)
                {
                    viewModel.CancelSavePresetCommand.Execute(null);
                    e.Handled = true;
                    return;
                }

                Close();
                return;
            }

            if (e.Key == Key.Enter
                && viewModel.IsSavePresetOpen
                && PresetNameBox.IsFocused)
            {
                viewModel.ConfirmSavePresetCommand.Execute(null);
                e.Handled = true;
            }
        };
        Closed += (_, _) => _copyResetTimer?.Stop();
        // 高度自适应但不能超出屏幕工作区（640 宽 + 配比/手动态可能到 800+；小屏笔记本上
        // 让 ScrollViewer 接管滚动，窗口本身不伸出屏幕）。
        Opened += (_, _) =>
        {
            var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
            if (screen is not null && screen.Scaling > 0)
            {
                MaxHeight = Math.Min(900, Math.Max(420, screen.WorkingArea.Height / screen.Scaling - 48));
            }
        };
    }

    /// <summary>复制纯文本估算：只写剪贴板，不做任何外部动作；剪贴板不可用时静默。</summary>
    private async void CopyEstimate_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PriceCalculatorViewModel viewModel)
        {
            return;
        }

        var text = viewModel.BuildCopyText();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            {
                return;
            }

            await clipboard.SetTextAsync(text);
            viewModel.MarkCopied();
            _copyResetTimer?.Stop();
            _copyResetTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
            _copyResetTimer.Tick += (_, _) =>
            {
                _copyResetTimer?.Stop();
                viewModel.IsCopied = false;
            };
            _copyResetTimer.Start();
        }
        catch
        {
            // 剪贴板不可用（无显示服务器 / 平台受限）保持静默。
        }
    }
}
