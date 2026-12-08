using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tokenmetry.App.Controls;
using Tokenmetry.App.Services;
using Xunit;

namespace Tokenmetry.App.Headless.Tests.Styles;

/// <summary>
/// 下拉表现优化（2026-12-08）的 headless 契约：
/// 1. 弹层宽度在打开瞬间按选项固定（有上限、有缓存），滚动虚拟化换实现集合时不变；
/// 2. 打开淡入真实发生；关闭是即时的，不再重开弹层（独立审计后的取舍）；
/// 3. Tab 关闭不劫持焦点、点选/外部点击不让弹层复活；
/// 4. 条目主题：高亮层 + 强调条 + 内容跟手位移（结构断言，动画值不在 headless 合成器里赌）。
/// </summary>
public class ComboBoxPopupPolishTests
{
    [AvaloniaFact]
    public void Popup_width_is_stable_fits_the_widest_option_and_is_capped()
    {
        var labels = Enumerable.Range(0, 60)
            .Select(i => $"选项 {i:00}")
            .ToList();
        labels[45] = "这是一个很长很长的项目名称 / a very long project label for width locking";

        var (window, combo) = CreateWindow(labels);
        try
        {
            combo.IsDropDownOpen = true;
            Pump(combo);

            var (popup, border) = FindPopup(combo);
            Assert.True(popup.IsOpen);
            Assert.False(double.IsNaN(border.Width), "弹层宽度应被行为钉住");
            var initialWidth = border.Width;

            // 不滚动时只实现了顶部几项；宽度必须已经容下底部的长选项。
            var longest = new TextBlock { Text = labels[45], FontFamily = combo.FontFamily, FontSize = combo.FontSize };
            longest.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(initialWidth >= longest.DesiredSize.Width + 24,
                $"弹层宽度 {initialWidth:F1} 应容下最宽选项文本 {longest.DesiredSize.Width:F1} + 条目内距");

            // 滚到底：虚拟化换一批实现集合，宽度不得变化（回归锁：旧行为会一路变宽）。
            var scroll = border.GetVisualDescendants().OfType<ScrollViewer>().First();
            scroll.Offset = new Vector(0, scroll.Extent.Height);
            Pump(combo);

            Assert.Equal(initialWidth, border.Width);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void Popup_width_is_capped_for_absurdly_long_labels()
    {
        var labels = new List<string> { new('x', 2000), "短选项" };
        var (window, combo) = CreateWindow(labels);
        try
        {
            combo.IsDropDownOpen = true;
            Pump(combo);

            var (_, border) = FindPopup(combo);
            Assert.True(border.Width <= 520,
                $"弹层宽度应封顶 520，实测 {border.Width:F1}——超长项目名不能把弹层撑到屏幕外");
            Assert.True(border.Width >= combo.Bounds.Width, "弹层不应比触发框窄");
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void Reopening_uses_the_cached_width_without_re_measuring()
    {
        var labels = Enumerable.Range(0, 1000).Select(i => $"项目 {i:0000}").ToList();
        var (window, combo) = CreateWindow(labels);
        try
        {
            combo.IsDropDownOpen = true;
            Pump(combo);
            Assert.True(ComboBoxPopupPolish.GetLastMeasuredItemCount(combo) > 0,
                "首次打开应按上限测量一批条目");

            combo.IsDropDownOpen = false;
            Pump(combo);

            // 手动清零对账计数：若下一次打开重新测量，行为会把它写成新的条目数。
            combo.SetValue(ComboBoxPopupPolish.LastMeasuredItemCountProperty, 0);

            combo.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, ComboBoxPopupPolish.GetLastMeasuredItemCount(combo));
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void Open_fades_in_and_close_happens_immediately()
    {
        var (window, combo) = CreateWindow(["alpha", "beta", "gamma"]);
        try
        {
            combo.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            var (popup, border) = FindPopup(combo);
            Assert.True(popup.IsOpen);

            // 动画钟起步阶段应还没到终值（首帧由 FillMode 压住 0/接近 0）。
            var initialOpacity = border.Opacity;
            Assert.True(initialOpacity < 0.9,
                $"打开应立即从淡入起点开始，实测 opacity={initialOpacity:0.##}");

            for (var i = 0; i < 120 && border.Opacity < 0.999; i++)
            {
                window.InvalidateVisual();
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Thread.Sleep(1);
            }

            Assert.True(border.Opacity > 0.99, $"淡入应落定到 1，实测 {border.Opacity:0.##}");

            // 关闭即收起：不重开、不演 120ms 淡出、不改变 IsDropDownOpen 契约。
            combo.IsDropDownOpen = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(combo.IsDropDownOpen);
            Assert.False(popup.IsOpen);

            Pump(combo);
            Assert.False(combo.IsDropDownOpen, "关闭后弹层不得被行为重新打开");
            Assert.False(popup.IsOpen);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void Tab_close_moves_focus_to_the_next_control_and_stays_closed()
    {
        // 不预选条目：PopupOpened 不会把焦点移到条目，ComboBox 自己处理 Tab 并关闭弹层。
        // 回归锁：关闭后行为不得再把弹层拉回来（审计前的重放会）。
        var (window, combo, next) = CreateWindowWithNextTextBox(["alpha", "beta", "gamma"]);
        try
        {
            combo.Focus(NavigationMethod.Tab);
            combo.IsDropDownOpen = true;
            Pump(combo);
            Assert.True(combo.IsDropDownOpen);
            Assert.True(combo.IsFocused, "无选中项时弹层打开不应把焦点移进条目");

            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
            Dispatcher.UIThread.RunJobs();
            Pump(combo);

            Assert.False(combo.IsDropDownOpen, "Tab 关闭下拉后不得被行为重开");
            Assert.True(next.IsFocused,
                $"Tab 应把焦点交给下一个控件，实际 {TopLevel.GetTopLevel(combo)?.FocusManager?.GetFocusedElement()}");
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void Selecting_an_item_closes_without_replaying_the_popup()
    {
        var (window, combo) = CreateWindow(["alpha", "beta", "gamma"]);
        try
        {
            combo.IsDropDownOpen = true;
            Pump(combo);

            var (_, border) = FindPopup(combo);
            var item = border.GetVisualDescendants().OfType<ComboBoxItem>().First();
            var point = item.TranslatePoint(
                new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window);
            Assert.NotNull(point);

            window.MouseDown(point!.Value, MouseButton.Left);
            window.MouseUp(point.Value, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("alpha", combo.SelectedItem);
            Assert.False(combo.IsDropDownOpen);
            Assert.False(FindPopup(combo).Popup.IsOpen);

            Pump(combo);
            Assert.False(combo.IsDropDownOpen, "点选条目后弹层不得复活");
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void Outside_click_closes_without_replaying_or_focusing_a_popup_item()
    {
        var combo = new ComboBox
        {
            Width = 120,
            ItemsSource = new[] { "alpha", "beta" },
            SelectedIndex = 0,
            ItemTemplate = new FuncDataTemplate<string>((text, _) => new TextBlock { Text = text }, true),
        };
        var button = new Button { Content = "outside", Margin = new Thickness(0, 200, 0, 0) };
        var window = new TestWindow
        {
            Width = 480,
            Height = 360,
            Content = new StackPanel { Children = { combo, button } },
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        try
        {
            combo.IsDropDownOpen = true;
            Pump(combo);

            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window);
            Assert.NotNull(point);
            window.MouseDown(point!.Value, MouseButton.Left);
            window.MouseUp(point.Value, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            Assert.False(combo.IsDropDownOpen);
            Pump(combo);
            Assert.False(combo.IsDropDownOpen, "外部点击关闭后弹层不得复活");

            var focused = TopLevel.GetTopLevel(combo)?.FocusManager?.GetFocusedElement();
            Assert.IsNotType<ComboBoxItem>(focused);
            Assert.False(combo.IsFocused,
                $"外部点击后不应被程序化焦点抢回 ComboBox，实际焦点 {focused}");
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void Hover_lights_the_highlight_and_accent_bar()
    {
        var (window, combo) = CreateWindow(["alpha", "beta", "gamma"]);
        try
        {
            combo.IsDropDownOpen = true;
            Pump(combo);

            var (_, border) = FindPopup(combo);
            var item = border.GetVisualDescendants().OfType<ComboBoxItem>().Skip(1).First();
            var highlight = item.GetVisualDescendants().OfType<Border>().First(b => b.Name == "Highlight");
            var accent = item.GetVisualDescendants().OfType<Border>().First(b => b.Name == "Accent");
            Assert.True(highlight.Opacity < 0.01, "未悬停时高亮层应隐藏");
            Assert.True(accent.Opacity < 0.01, "未悬停时强调条应隐藏");

            var point = item.TranslatePoint(
                new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window);
            Assert.NotNull(point);
            window.MouseMove(point!.Value);

            for (var i = 0; i < 120 && (highlight.Opacity < 0.99 || accent.Opacity < 0.99); i++)
            {
                window.InvalidateVisual();
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Thread.Sleep(1);
            }

            Assert.True(highlight.Opacity > 0.9,
                $"指针悬停后高亮层应亮起（120ms 过渡），实测 {highlight.Opacity:0.##}");
            Assert.True(accent.Opacity > 0.9,
                $"指针悬停后强调条应亮起（120ms 过渡），实测 {accent.Opacity:0.##}");
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void Item_theme_has_highlight_accent_and_transitions()
    {
        var (window, combo) = CreateWindow(["alpha", "beta", "gamma"]);
        try
        {
            combo.SelectedIndex = 0;
            combo.IsDropDownOpen = true;
            Pump(combo);

            var (_, border) = FindPopup(combo);
            var items = border.GetVisualDescendants().OfType<ComboBoxItem>().ToList();
            var item = items[0];
            var highlight = item.GetVisualDescendants().OfType<Border>().First(b => b.Name == "Highlight");
            var accent = item.GetVisualDescendants().OfType<Border>().First(b => b.Name == "Accent");
            var presenter = item.GetVisualDescendants().OfType<ContentPresenter>()
                .First(p => p.Name == "PART_ContentPresenter");

            // Semi 的条目内距令牌（Shared/ComboBox.axaml）在资源查找链上可用；
            // 掉回 0 会让弹层与内容错位，也说明重主题没接上。
            Assert.Equal(new Thickness(12, 8), item.Padding);

            Assert.NotNull(highlight.Background);
            Assert.NotNull(highlight.Transitions);
            Assert.Contains(highlight.Transitions!, t => t is DoubleTransition);
            Assert.NotNull(accent.Background);
            Assert.NotNull(accent.Transitions);
            Assert.Contains(accent.Transitions!, t => t is DoubleTransition);
            Assert.NotNull(presenter.Transitions);
            Assert.Contains(presenter.Transitions!, t => t is TransformOperationsTransition);

            // 选中态的 selected 底色要压过基线 hover 底色，与未选中条目不同源。
            var otherHighlight = items[1].GetVisualDescendants().OfType<Border>()
                .First(b => b.Name == "Highlight");
            Assert.NotEqual(ColorOf(otherHighlight.Background), ColorOf(highlight.Background));
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void Accent_bar_is_visible_against_every_palette_popup_background()
    {
        // 审计发现 Kanagawa 的 AppNavHover 与弹层底同色、Nord 几乎同色；hover 底色本身
        // 由画板决定，不能强求。确保强调条（AppNavActiveIndicatorBrush）在每套画板/模式上
        // 与弹层底至少达到非文本 UI 组件的 3:1 对比度。
        foreach (var palette in ThemePaletteCatalog.All)
        {
            if (palette.CreateDictionary is null)
            {
                continue; // 默认画板常驻 Tokens.axaml，不在生成画板字典里
            }

            var dict = palette.CreateDictionary();
            foreach (var mode in palette.Modes)
            {
                var variant = mode switch
                {
                    "light" => ThemeVariant.Light,
                    "dark" => ThemeVariant.Dark,
                    _ => null,
                };
                if (variant is null ||
                    !dict.ThemeDictionaries.TryGetValue(variant, out var modeResource))
                {
                    continue;
                }

                var modeDict = Assert.IsAssignableFrom<ResourceDictionary>(modeResource);
                var accent = Assert.IsType<SolidColorBrush>(modeDict["AppNavActiveIndicatorBrush"]);
                var popup = Assert.IsType<SolidColorBrush>(modeDict["ComboBoxPopupBackground"]);
                var ratio = ContrastRatio(accent.Color, popup.Color);
                Assert.True(ratio >= 3.0,
                    $"{palette.Id}/{mode}: 强调条与弹层底对比度仅 {ratio:F2}:1（应 ≥ 3:1）");
            }
        }
    }

    private static double ContrastRatio(Color a, Color b)
    {
        var la = RelativeLuminance(a);
        var lb = RelativeLuminance(b);
        var lighter = Math.Max(la, lb);
        var darker = Math.Min(la, lb);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double RelativeLuminance(Color color)
    {
        static double Channel(byte value)
        {
            var c = value / 255d;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    private static Color ColorOf(IBrush? brush) => Assert.IsType<SolidColorBrush>(brush).Color;

    private static (Window Window, ComboBox Combo) CreateWindow(IReadOnlyList<string> labels)
    {
        var combo = new ComboBox
        {
            Width = 120,
            MaxDropDownHeight = 160,
            ItemsSource = labels,
            ItemTemplate = new FuncDataTemplate<string>(
                (text, _) => new TextBlock { Text = text }, true),
        };
        var window = new TestWindow { Width = 480, Height = 360, Content = combo };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        return (window, combo);
    }

    private static (Window Window, ComboBox Combo, TextBox Next) CreateWindowWithNextTextBox(
        IReadOnlyList<string> labels)
    {
        var combo = new ComboBox
        {
            Width = 120,
            MaxDropDownHeight = 160,
            ItemsSource = labels,
            ItemTemplate = new FuncDataTemplate<string>(
                (text, _) => new TextBlock { Text = text }, true),
        };
        var next = new TextBox { Width = 160 };
        var window = new TestWindow
        {
            Width = 480,
            Height = 360,
            Content = new StackPanel { Children = { combo, next } },
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        return (window, combo, next);
    }

    private static (Popup Popup, Border Border) FindPopup(ComboBox combo)
    {
        var popup = combo.GetVisualDescendants().OfType<Popup>().First();
        return (popup, Assert.IsType<Border>(popup.Child));
    }

    private static void Pump(Visual frameSource, int iterations = 20)
    {
        for (var i = 0; i < iterations; i++)
        {
            frameSource.InvalidateVisual();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(1);
        }
    }
}
