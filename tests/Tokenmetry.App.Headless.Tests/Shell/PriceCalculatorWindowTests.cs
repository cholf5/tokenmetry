using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tokenmetry.App.Services;
using Tokenmetry.App.ViewModels;
using Tokenmetry.App.Views;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Services;
using Xunit;

namespace Tokenmetry.App.Headless.Tests.Shell;

/// <summary>
/// 模型计价器（I-CALC）headless 验证：窗口能 Show 出来、AutoCompleteBox 接住 VM 的候选清单、
/// 输入驱动实时重算并落到明细区、启动器单例语义（重复 Show 激活同一窗、关窗后重建）。
/// 断言不涉及任何界面文案（语言无关纪律）；数据用本地小目录，不触 DI 与真实用户数据。
/// </summary>
public class PriceCalculatorWindowTests
{
    private static ModelCatalog TestCatalog()
    {
        return new ModelCatalog(snapshotEntries: new[]
        {
            new ModelPriceEntry
            {
                ModelId = "test-model",
                Provider = "vendor-x",
                InputPerMillion = 3m,
                OutputPerMillion = 15m,
                CacheReadPerMillion = 0.3m,
                CacheWritePerMillion = 3.75m,
            },
        });
    }

    [AvaloniaFact]
    public void Window_shows_and_renders_live_estimate()
    {
        var window = new PriceCalculatorWindow
        {
            DataContext = new PriceCalculatorViewModel(TestCatalog()),
        };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();

            var picker = window.FindControl<AutoCompleteBox>("ModelPicker");
            Assert.NotNull(picker);
            Assert.NotEmpty(picker!.ItemsSource!.Cast<object>());

            var vm = (PriceCalculatorViewModel)window.DataContext!;
            vm.SelectedModel = vm.ModelOptions.Single(o => o.Id == "test-model");
            vm.InputTokensText = "1,000,000";
            vm.OutputTokensText = "1M";
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();

            Assert.True(vm.HasResult);
            // 账单卡（CostReceipt）已挂到可视树上，费用行随输入实时刷新。
            var receipt = window.GetVisualDescendants().OfType<Border>()
                .Single(b => b.Name == "CostReceipt");
            Assert.True(receipt.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Receipt_card_stays_visible_with_empty_state()
    {
        var viewModel = new PriceCalculatorViewModel(TestCatalog());
        var window = new PriceCalculatorWindow { DataContext = viewModel };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();

            // 没选模型、没填价：结果为空，但账单卡不能消失（此前整卡隐藏，像功能坏了）。
            Assert.False(viewModel.HasResult);
            var receipt = window.GetVisualDescendants().OfType<Border>()
                .Single(b => b.Name == "CostReceipt");
            Assert.True(receipt.IsVisible);
        }
        finally
        {
            viewModel.Detach();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Ratio_mode_shows_ratio_panel_and_prices_cache_write()
    {
        var settings = new AppSettings();
        var viewModel = new PriceCalculatorViewModel(TestCatalog(), settings);
        var window = new PriceCalculatorWindow { DataContext = viewModel };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();

            viewModel.SelectedModel = viewModel.ModelOptions.Single(o => o.Id == "test-model");
            viewModel.IsRatioMode = true;
            viewModel.TotalTokensText = "1,000,000";
            viewModel.RatioInputText = "20";
            viewModel.RatioCacheReadText = "65";
            viewModel.RatioCacheWriteText = "5";
            viewModel.RatioOutputText = "10";
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();

            Assert.True(viewModel.HasResult);
            Assert.False(string.IsNullOrEmpty(viewModel.CacheWriteCostText));
            Assert.Equal("ratio", settings.PriceCalculatorUsageMode);
            Assert.NotNull(settings.PriceCalculatorRatios);

            var detail = window.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "DetailPanel");
            var ratio = window.GetVisualDescendants().OfType<StackPanel>().Single(g => g.Name == "RatioPanel");
            Assert.False(detail.IsVisible);
            Assert.True(ratio.IsVisible);
        }
        finally
        {
            viewModel.Detach();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Ratio_mode_columns_align_labels_and_fields()
    {
        var viewModel = new PriceCalculatorViewModel(TestCatalog());
        var window = new PriceCalculatorWindow { DataContext = viewModel };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            viewModel.IsRatioMode = true;
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();

            static double Top(Control control, Window host) =>
                control.TranslatePoint(default(Point), host)!.Value.Y;

            var totalLabel = window.FindControl<TextBlock>("RatioTotalLabel")!;
            var presetLabel = window.FindControl<TextBlock>("RatioPresetLabel")!;
            var totalBox = window.FindControl<TextBox>("TotalTokensBox")!;
            var presetPicker = window.FindControl<ComboBox>("PresetPicker")!;

            // 回归锁：右列表头的「保存当前配比」按钮按 Semi 默认按钮高度撑高表头，曾把右列
            // 标签与控件整体压低约 15px。两列表头同排、控件行同顶，两列才对得齐。
            Assert.InRange(Math.Abs(Top(totalLabel, window) - Top(presetLabel, window)), 0, 1);
            Assert.InRange(Math.Abs(Top(totalBox, window) - Top(presetPicker, window)), 0, 1);
        }
        finally
        {
            viewModel.Detach();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Ratio_preset_can_be_saved_reapplied_and_deleted()
    {
        var settings = new AppSettings();
        var viewModel = new PriceCalculatorViewModel(TestCatalog(), settings);
        var window = new PriceCalculatorWindow { DataContext = viewModel };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            viewModel.IsRatioMode = true;
            viewModel.RatioInputText = "10";
            viewModel.RatioCacheReadText = "60";
            viewModel.RatioCacheWriteText = "10";
            viewModel.RatioOutputText = "20";

            viewModel.BeginSavePresetCommand.Execute(null);
            viewModel.PresetNameText = "mine";
            viewModel.ConfirmSavePresetCommand.Execute(null);

            var saved = viewModel.Presets.Single(p => p.Name == "mine");
            Assert.False(saved.IsBuiltIn);
            Assert.Same(saved, viewModel.SelectedPreset);
            Assert.Single(settings.PriceCalculatorRatioPresets);

            // 手改配比 → 与预设不再一致，选中项清空；再套回来应恢复 10/60/10/20。
            viewModel.RatioInputText = "1";
            Assert.Null(viewModel.SelectedPreset);
            viewModel.SelectedPreset = viewModel.Presets.Single(p => p.Name == "mine");
            Assert.Equal("10", viewModel.RatioInputText);
            Assert.Equal("60", viewModel.RatioCacheReadText);

            viewModel.DeletePresetCommand.Execute(null);
            Assert.DoesNotContain(viewModel.Presets, p => p.Name == "mine");
            Assert.Empty(settings.PriceCalculatorRatioPresets);
        }
        finally
        {
            viewModel.Detach();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Price_calculator_renders_light_and_dark_screenshots_for_archive()
    {
        var archiveDir = Environment.GetEnvironmentVariable("TOKENMETRY_PRICE_CALC_PREVIEW_DIR");
        var cases = new (ThemeVariant Variant, PriceCalculatorUsageMode Mode, bool Manual, string File)[]
        {
            (ThemeVariant.Light, PriceCalculatorUsageMode.Detail, false, "price-calculator-detail-light.png"),
            (ThemeVariant.Light, PriceCalculatorUsageMode.Ratio, false, "price-calculator-ratio-light.png"),
            (ThemeVariant.Dark, PriceCalculatorUsageMode.Ratio, false, "price-calculator-ratio-dark.png"),
            (ThemeVariant.Light, PriceCalculatorUsageMode.Detail, true, "price-calculator-manual-light.png"),
        };

        foreach (var (variant, mode, manual, fileName) in cases)
        {
            var viewModel = new PriceCalculatorViewModel(TestCatalog());
            var window = new PriceCalculatorWindow
            {
                DataContext = viewModel,
                RequestedThemeVariant = variant,
            };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();

                // 选中态必须在挂树之后设置：AutoCompleteBox 的 Text 绑定会在装入时把
                // 构造期预选的模型清掉（真实使用里也总是先开窗再选）。
                viewModel.SelectedModel = viewModel.ModelOptions.Single(o => o.Id == "test-model");
                viewModel.InputTokensText = "2,000,000";
                viewModel.CacheHitRateText = "80";
                viewModel.CacheWriteTokensText = "50,000";
                viewModel.OutputTokensText = "100,000";
                viewModel.UsageMode = mode;
                viewModel.TotalTokensText = "10,000,000";
                viewModel.RatioInputText = "20";
                viewModel.RatioCacheReadText = "65";
                viewModel.RatioCacheWriteText = "5";
                viewModel.RatioOutputText = "10";
                if (mode == PriceCalculatorUsageMode.Ratio)
                {
                    // 展示「自定义预设已选中」的真实状态（截图不参与断言，名称仅作视觉样本）。
                    viewModel.BeginSavePresetCommand.Execute(null);
                    viewModel.PresetNameText = "日常编码";
                    viewModel.ConfirmSavePresetCommand.Execute(null);
                }

                if (manual)
                {
                    viewModel.ManualPrices = true;
                    viewModel.ManualInputPriceText = "3";
                    viewModel.ManualOutputPriceText = "15";
                }

                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);

                if (!string.IsNullOrWhiteSpace(archiveDir))
                {
                    Directory.CreateDirectory(archiveDir);
                    var path = Path.Combine(archiveDir, fileName);
                    frame.Save(path, new PngBitmapEncoderOptions());
                    Assert.True(File.Exists(path), $"截图未生成：{path}");
                }
            }
            finally
            {
                viewModel.Detach();
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }
    }

    [AvaloniaFact]
    public void Launcher_reuses_window_and_rebuilds_after_close()
    {
        var launcher = new PriceCalculatorLauncher(TestCatalog());
        try
        {
            launcher.Show();
            Dispatcher.UIThread.RunJobs();

            var first = launcher.CurrentWindow;
            Assert.NotNull(first);
            Assert.True(first!.IsVisible);

            launcher.Show(); // 已开 → 激活同一实例，不开第二扇
            Dispatcher.UIThread.RunJobs();
            Assert.Same(first, launcher.CurrentWindow);

            first.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(launcher.CurrentWindow); // 关窗即弃

            launcher.Show(); // 重建新窗（拿到目录最新快照）
            Dispatcher.UIThread.RunJobs();
            var second = launcher.CurrentWindow;
            Assert.NotNull(second);
            Assert.NotSame(first, second);

            second!.Close();
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            // 收尾：若断言中途失败，清掉挂着的计价器窗（不污染后续用例）。
            launcher.CurrentWindow?.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
