using Tokenmetry.Infrastructure.Configuration;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Tokenmetry.App.Controls;
using Tokenmetry.App.Localization;
using Tokenmetry.App.Services;
using Tokenmetry.App.ViewModels;
using Tokenmetry.Core.Models;
using Xunit;

namespace Tokenmetry.App.Headless.Tests.Shell;

/// <summary>
/// 顶栏时间范围选择器控件（D-020）的 headless 契约：Flyout 弹层真实打开、档位清单不含
/// 自定义哨兵（内置 8 + 预设，计数联动）、点「自定义范围…」进入 drill-in 面板而不是直接切档、
/// 面板内输入/日历选择只改草稿、「应用」才切档并只触发一轮查询、取消/点层外丢弃草稿。
/// </summary>
public class TimeRangePickerTests
{
    private sealed class FakeStore : IAppSettingsStore
    {
        public Task<AppSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(new AppSettings());

        public Task SaveAsync(AppSettings settings, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static (Window Window, TimeRangePicker Picker, TimeRangePickerViewModel Vm, FilterStateService Filters) CreateHost()
    {
        var filters = new FilterStateService();
        var presets = new TimeRangePresetService(filters, new AppSettings(), new FakeStore());
        presets.Load();
        var vm = new TimeRangePickerViewModel(filters, presets);
        var picker = new TimeRangePicker { DataContext = vm };
        var window = new TestWindow { Content = picker };
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return (window, picker, vm, filters);
    }

    private static Flyout OpenFlyout(TimeRangePicker picker)
    {
        var button = picker.GetVisualDescendants().OfType<DropDownButton>().Single();
        var flyout = Assert.IsType<Flyout>(button.Flyout);
        flyout.ShowAt(button);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return flyout;
    }

    private static T Find<T>(Flyout flyout, string name) where T : Control =>
        ((Control)flyout.Content!).GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static ListBox FindList(Flyout flyout) =>
        ((Control)flyout.Content!).GetVisualDescendants().OfType<ListBox>().Single();

    /// <summary>真实指针点击双月日历里的某一天（日期格子是 Button，Tag 为 DateTime）。</summary>
    private static void ClickDay(Window window, DualMonthCalendar calendar, DateTime date)
    {
        var button = calendar.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Tag is DateTime tagged && tagged.Date == date.Date);
        var center = button.TranslatePoint(
            new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window);
        Assert.NotNull(center);
        window.MouseDown(center!.Value, MouseButton.Left);
        window.MouseUp(center.Value, MouseButton.Left);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Flyout_lists_builtins_without_custom_sentinel_and_selection_applies()
    {
        var (window, picker, _, filters) = CreateHost();

        var flyout = OpenFlyout(picker);
        var listBox = FindList(flyout);

        // 自定义档不再是可选中清单项：内置 8 项（本用例未加预设）
        Assert.Equal(8, listBox.ItemCount);
        Assert.DoesNotContain(listBox.Items.Cast<TimeRangeOption>(), o => o.IsCustom);
        Assert.Same(TimeRangeOption.Default, listBox.SelectedItem);

        var item = Assert.IsType<ListBoxItem>(listBox.GetRealizedContainers().First(c =>
            c is ListBoxItem lbi && ((TimeRangeOption)lbi.DataContext!).Id == "ThisMonth"));
        item.IsSelected = true;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal("ThisMonth", filters.TimeRange.Id);
        Assert.False(flyout.IsOpen);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Custom_entry_opens_panel_without_switching_and_apply_commits_once()
    {
        var (window, picker, vm, filters) = CreateHost();

        var flyout = OpenFlyout(picker);
        var customButton = Find<Button>(flyout, "CustomRangeButton");
        customButton.Command!.Execute(null);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        // drill-in：弹层保持开，但筛选还停在原档位——点入口不等于切换
        Assert.True(flyout.IsOpen);
        Assert.True(vm.IsCustomPanelOpen);
        Assert.False(filters.IsCustomRange);
        Assert.True(Find<StackPanel>(flyout, "CustomPanel").IsVisible);

        var fromBox = Find<TextBox>(flyout, "CustomFromBox");
        var toBox = Find<TextBox>(flyout, "CustomToBox");
        fromBox.Text = "2026-02-01";
        toBox.Text = "2026-02-08";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.True(vm.CanApplyCustom);

        var querySignals = 0;
        filters.PropertyChanged += (_, e) =>
        {
            if (FilterStateService.AffectsQueries(e.PropertyName))
            {
                querySignals++;
            }
        };

        Find<Button>(flyout, "CustomApplyButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, querySignals);
        Assert.True(filters.IsCustomRange);
        Assert.Equal(new DateOnly(2026, 2, 1), DateOnly.FromDateTime(filters.CustomFromDate!.Value.Date));
        Assert.Equal(new DateOnly(2026, 2, 8), DateOnly.FromDateTime(filters.CustomToDate!.Value.Date));
        Assert.False(flyout.IsOpen);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Reversed_dates_show_validation_and_block_apply()
    {
        var (window, picker, vm, filters) = CreateHost();

        var flyout = OpenFlyout(picker);
        Find<Button>(flyout, "CustomRangeButton").Command!.Execute(null);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Find<TextBox>(flyout, "CustomFromBox").Text = "2026-12-10";
        Find<TextBox>(flyout, "CustomToBox").Text = "2026-12-01";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.False(vm.CanApplyCustom);
        Assert.False(vm.TryApplyCustom());
        Assert.True(vm.HasValidationError);
        // 校验行常驻占位（无错误时为空串）：可见性恒真，出现错误以文本非空表达。
        Assert.False(string.IsNullOrEmpty(Find<TextBlock>(flyout, "CustomValidationText").Text));
        Assert.False(filters.IsCustomRange);
        Assert.True(flyout.IsOpen);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Cancel_discards_draft_and_reopening_shows_list_again()
    {
        var (window, picker, vm, filters) = CreateHost();

        var flyout = OpenFlyout(picker);
        Find<Button>(flyout, "CustomRangeButton").Command!.Execute(null);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Find<TextBox>(flyout, "CustomFromBox").Text = "2026-02-01";
        Find<TextBox>(flyout, "CustomToBox").Text = "2026-02-08";

        Find<Button>(flyout, "CustomCancelButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.False(flyout.IsOpen);
        Assert.False(filters.IsCustomRange);
        Assert.False(vm.IsCustomPanelOpen);

        var flyout2 = OpenFlyout(picker);
        Assert.False(vm.IsCustomPanelOpen);
        Assert.True(FindList(flyout2).IsVisible);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Calendar_range_selection_updates_draft_texts()
    {
        var (window, picker, vm, filters) = CreateHost();

        var flyout = OpenFlyout(picker);
        Find<Button>(flyout, "CustomRangeButton").Command!.Execute(null);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var calendar = Find<DualMonthCalendar>(flyout, "RangeCalendar");
        // 固定双月视图到 2026-02（左）/ 2026-03（右），再走真实指针点击两次成段。
        vm.DraftFromText = "2026-02-01";
        vm.DraftToText = "2026-02-01";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Assert.Equal(new DateTime(2026, 2, 1), calendar.DisplayMonth);

        ClickDay(window, calendar, new DateTime(2026, 2, 10));
        ClickDay(window, calendar, new DateTime(2026, 2, 20));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(new DateTime(2026, 2, 10), vm.DraftFromDate);
        Assert.Equal(new DateTime(2026, 2, 20), vm.DraftToDate);
        Assert.Equal("2026-02-10", Find<TextBox>(flyout, "CustomFromBox").Text);
        Assert.Equal("2026-02-20", Find<TextBox>(flyout, "CustomToBox").Text);
        Assert.False(filters.IsCustomRange); // 草稿未应用

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Added_presets_are_below_builtins_with_section_header_and_selectable()
    {
        var filters = new FilterStateService();
        var settings = new AppSettings();
        var presets = new TimeRangePresetService(filters, settings, new FakeStore());
        presets.Load();
        Assert.Null(presets.TryAdd(RelativeRangeSpec.Rolling(21), "冲刺", out _));
        Assert.Null(presets.TryAdd(RelativeRangeSpec.Week(0), null, out var weekId));

        var vm = new TimeRangePickerViewModel(filters, presets);
        var picker = new TimeRangePicker { DataContext = vm };
        var window = new TestWindow { Content = picker };
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var flyout = OpenFlyout(picker);
        var listBox = FindList(flyout);

        // 内置 8 → 用户预设（自定义入口是列表下方的按钮，不占清单项）
        Assert.Equal(8 + 2, listBox.ItemCount);
        var options = listBox.Items.Cast<TimeRangeOption>().ToList();
        Assert.False(options[0].IsPreset);
        Assert.True(options[8].IsPreset);
        Assert.True(options[9].IsPreset);
        Assert.Equal("冲刺", options[8].Label);
        Assert.True(options[8].ShowPresetHeader);
        Assert.False(options[9].ShowPresetHeader);

        var weekItem = Assert.IsType<ListBoxItem>(listBox.GetRealizedContainers().First(c =>
            c is ListBoxItem item && ((TimeRangeOption)item.DataContext!).Id == weekId));
        weekItem.IsSelected = true;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(weekId, filters.TimeRange.Id);
        Assert.False(flyout.IsOpen);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    /// <summary>选中用户预设时，选中底色只覆盖档位行本身：同一列表项里的
    /// 「我的预设」小标题与分隔线不跟着变蓝（旧版把标题画在可选中项内，整块都高亮）。</summary>
    [AvaloniaFact]
    public void Selected_preset_highlight_covers_option_row_not_section_header()
    {
        var filters = new FilterStateService();
        var presets = new TimeRangePresetService(filters, new AppSettings(), new FakeStore());
        presets.Load();
        Assert.Null(presets.TryAdd(RelativeRangeSpec.Rolling(21), "冲刺", out var presetId));

        var vm = new TimeRangePickerViewModel(filters, presets);
        var picker = new TimeRangePicker { DataContext = vm };
        var window = new TestWindow { Content = picker };
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var flyout = OpenFlyout(picker);
        var listBox = FindList(flyout);
        var item = Assert.IsType<ListBoxItem>(listBox.GetRealizedContainers().First(c =>
            c is ListBoxItem lbi && ((TimeRangeOption)lbi.DataContext!).Id == presetId));
        item.IsSelected = true;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.False(flyout.IsOpen); // 选中常规档即收层

        // 重开弹层检查选中态（收层后的控件不在视觉根下，资源解析不可靠）。
        flyout = OpenFlyout(picker);
        listBox = FindList(flyout);
        item = Assert.IsType<ListBoxItem>(listBox.GetRealizedContainers().First(c =>
            c is ListBoxItem lbi && ((TimeRangeOption)lbi.DataContext!).Id == presetId));
        Assert.True(item.IsSelected);

        // 整项底色透明：高亮不再铺满含小标题的整个列表项。
        Assert.Equal(0, Assert.IsAssignableFrom<ISolidColorBrush>(item.Background).Color.A);

        // 选中底色落在档位行（time-range-row）上。
        var row = item.GetVisualDescendants().OfType<Border>()
            .Single(b => b.Classes.Contains("time-range-row"));
        Assert.True(Assert.IsAssignableFrom<ISolidColorBrush>(row.Background).Color.A > 0);

        // 「我的预设」小标题在行 Border 之外，不属于高亮区域。
        var headerText = item.GetVisualDescendants().OfType<TextBlock>()
            .Single(t => t.Text == Translations.Instance.TimeRangePresetsSection);
        Assert.DoesNotContain(headerText, row.GetVisualDescendants());

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }
}
