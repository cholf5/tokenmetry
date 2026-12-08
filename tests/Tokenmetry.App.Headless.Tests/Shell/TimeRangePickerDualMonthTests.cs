using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Tokenmetry.App.Controls;
using Tokenmetry.App.Localization;
using Tokenmetry.App.Services;
using Tokenmetry.App.ViewModels;
using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;
using Xunit;

namespace Tokenmetry.App.Headless.Tests.Shell;

/// <summary>
/// P3 双月范围日历 + 快捷跨度的 headless 契约：跨月两次点击成段、第三击重置、整体翻两个月、
/// 键盘方向键/Enter/PageDown 可达、+7/+30/+90 只改草稿（含端点、不查库）、应用仍只发一轮
/// 查询信号，以及加宽后的面板在宽/高上都不被弹层裁切（含校验态）。
/// </summary>
public class TimeRangePickerDualMonthTests
{
    private sealed class FakeQueryService : IUsageQueryService
    {
        public int DailyCalls { get; private set; }

        public IReadOnlyList<DailyUsagePoint> Daily { get; set; } = [];

        public Task<IReadOnlyList<DailyUsagePoint>> GetDailySeriesAsync(
            UsageQueryFilter filter, CancellationToken ct = default)
        {
            DailyCalls++;
            return Task.FromResult(Daily);
        }

        public Task<UsageKpiResult> GetKpiAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult(new UsageKpiResult());

        public Task<IReadOnlyList<DimensionUsageRow>> GetAgentBreakdownAsync(
            UsageQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DimensionUsageRow>>([]);

        public Task<IReadOnlyList<DimensionUsageRow>> GetModelBreakdownAsync(
            UsageQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DimensionUsageRow>>([]);

        public Task<IReadOnlyList<string>> GetRawModelNamesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<DimensionUsageRow>> GetProjectBreakdownAsync(
            UsageQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DimensionUsageRow>>([]);

        public Task<SessionListResult> GetSessionsAsync(
            SessionListQuery query, CancellationToken ct = default) =>
            Task.FromResult(new SessionListResult());

        public Task<HourlyDistributionResult> GetHourlyDistributionAsync(
            UsageQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult(new HourlyDistributionResult());
    }

    private static DailyUsagePoint Point(DateTime day, long tokens) => new()
    {
        Day = new DateOnly(day.Year, day.Month, day.Day).ToString("yyyy-MM-dd"),
        TotalTokens = tokens,
        HasData = true,
    };

    private static List<DailyUsagePoint> RecentDays(int days)
    {
        var today = DateTime.Today;
        return Enumerable.Range(0, days)
            .Select(i => Point(today.AddDays(i - (days - 1)), 1_000 + (i * 100)))
            .ToList();
    }

    private static (Window Window, TimeRangePicker Picker, TimeRangePickerViewModel Vm,
        FilterStateService Filters, FakeQueryService? Query) CreateHost(
        TimeRangeOption? range = null,
        bool withQuery = false,
        IReadOnlyList<DailyUsagePoint>? daily = null)
    {
        var filters = new FilterStateService { TimeRange = range ?? TimeRangeOption.Default };
        var query = withQuery ? new FakeQueryService { Daily = daily ?? [] } : null;
        var vm = new TimeRangePickerViewModel(filters, presets: null, usageQuery: query);
        var picker = new TimeRangePicker { DataContext = vm };
        var window = new TestWindow { Content = picker };
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return (window, picker, vm, filters, query);
    }

    private static Flyout OpenPanel(TimeRangePicker picker)
    {
        var button = picker.GetVisualDescendants().OfType<DropDownButton>().Single();
        var flyout = Assert.IsType<Flyout>(button.Flyout);
        flyout.ShowAt(button);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var panel = (Control)flyout.Content!;
        panel.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Name == "CustomRangeButton")
            .Command!.Execute(null);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        return flyout;
    }

    private static T Find<T>(Flyout flyout, string name) where T : Control =>
        ((Control)flyout.Content!).GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static Button FindDayButton(DualMonthCalendar calendar, DateTime date) =>
        calendar.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Tag is DateTime tagged && tagged.Date == date.Date);

    private static IEnumerable<Button> DayButtons(DualMonthCalendar calendar) =>
        calendar.GetVisualDescendants().OfType<Button>().Where(b => b.Tag is DateTime);

    private static Button ButtonByName(Control root, string name) =>
        root.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);

    /// <summary>把双月视图固定到指定月份（通过输入框写入草稿触发 SyncFromDraft）。</summary>
    private static void RevealMonth(
        TimeRangePickerViewModel vm, DualMonthCalendar calendar, DateTime month)
    {
        var first = new DateTime(month.Year, month.Month, 1);
        vm.DraftFromText = first.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        vm.DraftToText = vm.DraftFromText;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Assert.Equal(first, calendar.DisplayMonth);
    }

    /// <summary>真实指针点击一个控件（按钮的命令/点击都经真实输入管线触发）。</summary>
    private static void ClickControl(Window window, Control control)
    {
        var center = control.TranslatePoint(
            new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window);
        Assert.NotNull(center);
        window.MouseDown(center!.Value, MouseButton.Left);
        window.MouseUp(center.Value, MouseButton.Left);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    private static void ClickDay(Window window, DualMonthCalendar calendar, DateTime date) =>
        ClickControl(window, FindDayButton(calendar, date));

    private static IFocusManager? FocusManagerOf(Control control) =>
        TopLevel.GetTopLevel(control)?.FocusManager;

    [AvaloniaFact]
    public void Cross_month_two_clicks_select_span_across_both_months()
    {
        var (window, picker, vm, filters, _) = CreateHost();

        var flyout = OpenPanel(picker);
        var calendar = Find<DualMonthCalendar>(flyout, "RangeCalendar");
        RevealMonth(vm, calendar, new DateTime(2026, 11, 1));

        // 起点在左月（11 月），终点在右月（12 月）：两次点击成段，不翻月。
        ClickDay(window, calendar, new DateTime(2026, 11, 25));
        ClickDay(window, calendar, new DateTime(2026, 12, 5));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(new DateTime(2026, 11, 25), vm.DraftFromDate);
        Assert.Equal(new DateTime(2026, 12, 5), vm.DraftToDate);
        Assert.Equal("2026-11-25", Find<TextBox>(flyout, "CustomFromBox").Text);
        Assert.Equal("2026-12-05", Find<TextBox>(flyout, "CustomToBox").Text);
        Assert.False(filters.IsCustomRange); // 草稿未应用

        // 选中带跨两个月可见：起点、终点与中段各自落在正确的月份格子上。
        // F7：中缝有意留断——两个月份是各自独立的 6 周栅格（行不对齐，如 11-30 在左月末行、
        // 12-01 在右月首行），因此这里只要求「每月各自完整成段」，不检查也不绘制跨中缝连接带。
        Assert.Contains("range-start", FindDayButton(calendar, new DateTime(2026, 11, 25)).Classes);
        Assert.Contains("range-middle", FindDayButton(calendar, new DateTime(2026, 11, 30)).Classes);
        Assert.Contains("range-middle", FindDayButton(calendar, new DateTime(2026, 12, 1)).Classes);
        Assert.Contains("range-end", FindDayButton(calendar, new DateTime(2026, 12, 5)).Classes);
        Assert.DoesNotContain("range-middle", FindDayButton(calendar, new DateTime(2026, 11, 24)).Classes);

        // 应用仍是原子提交：单轮查询信号 + 两端一次写入。
        var querySignals = 0;
        filters.PropertyChanged += (_, e) =>
        {
            if (FilterStateService.AffectsQueries(e.PropertyName))
            {
                querySignals++;
            }
        };

        ClickControl(window, Find<Button>(flyout, "CustomApplyButton"));

        Assert.Equal(1, querySignals);
        Assert.True(filters.IsCustomRange);
        Assert.Equal(new DateOnly(2026, 11, 25), DateOnly.FromDateTime(filters.CustomFromDate!.Value.Date));
        Assert.Equal(new DateOnly(2026, 12, 5), DateOnly.FromDateTime(filters.CustomToDate!.Value.Date));

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Third_click_after_completed_range_starts_a_new_selection()
    {
        var (window, picker, vm, _, _) = CreateHost();

        var flyout = OpenPanel(picker);
        var calendar = Find<DualMonthCalendar>(flyout, "RangeCalendar");
        RevealMonth(vm, calendar, new DateTime(2026, 11, 1));

        ClickDay(window, calendar, new DateTime(2026, 11, 10));
        ClickDay(window, calendar, new DateTime(2026, 11, 20));
        Assert.Equal(new DateTime(2026, 11, 10), vm.DraftFromDate);
        Assert.Equal(new DateTime(2026, 11, 20), vm.DraftToDate);

        // 第三击：从头立锚（单日），不是继续延长上一段。
        ClickDay(window, calendar, new DateTime(2026, 12, 8));
        Assert.Equal(new DateTime(2026, 12, 8), vm.DraftFromDate);
        Assert.Equal(new DateTime(2026, 12, 8), vm.DraftToDate);
        Assert.DoesNotContain("range-middle", FindDayButton(calendar, new DateTime(2026, 11, 15)).Classes);

        // 第四击反向补齐：仍按有序区间处理。
        ClickDay(window, calendar, new DateTime(2026, 12, 2));
        Assert.Equal(new DateTime(2026, 12, 2), vm.DraftFromDate);
        Assert.Equal(new DateTime(2026, 12, 8), vm.DraftToDate);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Reverse_cross_month_same_month_reversed_and_same_day_are_ordered()
    {
        var (window, picker, vm, _, _) = CreateHost();

        var flyout = OpenPanel(picker);
        var calendar = Find<DualMonthCalendar>(flyout, "RangeCalendar");
        RevealMonth(vm, calendar, new DateTime(2026, 11, 1));

        // 反向（先右后左）：12 月起点 → 11 月终点，仍按有序区间收口。
        ClickDay(window, calendar, new DateTime(2026, 12, 5));
        ClickDay(window, calendar, new DateTime(2026, 11, 25));
        Assert.Equal(new DateTime(2026, 11, 25), vm.DraftFromDate);
        Assert.Equal(new DateTime(2026, 12, 5), vm.DraftToDate);
        Assert.Contains("range-start", FindDayButton(calendar, new DateTime(2026, 11, 25)).Classes);
        Assert.Contains("range-end", FindDayButton(calendar, new DateTime(2026, 12, 5)).Classes);

        // 同月倒置：20 → 10。
        ClickDay(window, calendar, new DateTime(2026, 11, 20));
        ClickDay(window, calendar, new DateTime(2026, 11, 10));
        Assert.Equal(new DateTime(2026, 11, 10), vm.DraftFromDate);
        Assert.Equal(new DateTime(2026, 11, 20), vm.DraftToDate);

        // 同一日连点两次 = 1 天区间（range-single，不是起点/终点两态）。
        ClickDay(window, calendar, new DateTime(2026, 11, 15));
        ClickDay(window, calendar, new DateTime(2026, 11, 15));
        Assert.Equal(new DateTime(2026, 11, 15), vm.DraftFromDate);
        Assert.Equal(new DateTime(2026, 11, 15), vm.DraftToDate);
        var sameDayButton = FindDayButton(calendar, new DateTime(2026, 11, 15));
        Assert.Contains("range-single", sameDayButton.Classes);
        Assert.DoesNotContain("range-start", sameDayButton.Classes);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Escape_resets_anchor_and_view_before_reopening()
    {
        var (window, picker, vm, _, _) = CreateHost();

        var flyout = OpenPanel(picker);
        var calendar = Find<DualMonthCalendar>(flyout, "RangeCalendar");
        RevealMonth(vm, calendar, new DateTime(2026, 11, 1));

        // 第一击立锚后按 Esc：面板返回档位清单，草稿丢弃、锚点清除、双月回到当前月。
        ClickDay(window, calendar, new DateTime(2026, 11, 10));
        Assert.Equal(new DateTime(2026, 11, 10), vm.DraftFromDate);

        Find<TextBox>(flyout, "CustomFromBox").Focus();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "\u001b");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.False(vm.IsCustomPanelOpen);
        Assert.True(flyout.IsOpen);
        var currentMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        Assert.Equal(currentMonth, calendar.DisplayMonth);

        // 重新进面板：第一击必须只立单日；若旧锚点残留会与 11-10 误成一段。
        Find<Button>(flyout, "CustomRangeButton").Command!.Execute(null);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var target = calendar.DisplayMonth.AddDays(14);
        ClickDay(window, calendar, target);
        Assert.Equal(target, vm.DraftFromDate);
        Assert.Equal(target, vm.DraftToDate);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Enter_on_quick_span_button_runs_only_the_span_command()
    {
        var (window, picker, vm, filters, _) = CreateHost(TimeRangeOption.Last30Days);

        var flyout = OpenPanel(picker);
        Assert.True(vm.IsCustomPanelOpen);
        var start = vm.DraftFromDate!.Value.Date;

        var quick = Find<Button>(flyout, "QuickSpan7Button");
        quick.Focus();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Same(quick, FocusManagerOf(quick)!.GetFocusedElement());

        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        // 只执行 +7 命令，不触发面板 Enter 提交。
        Assert.Equal(start, vm.DraftFromDate);
        Assert.Equal(start.AddDays(6), vm.DraftToDate);
        Assert.True(vm.IsCustomPanelOpen);
        Assert.True(flyout.IsOpen);
        Assert.False(filters.IsCustomRange);

        // 空格同样只跑命令（Button 在 KeyUp 触发 Click），不触发面板 Enter 提交。
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(start, vm.DraftFromDate);
        Assert.Equal(start.AddDays(6), vm.DraftToDate);
        Assert.True(vm.IsCustomPanelOpen);
        Assert.True(flyout.IsOpen);
        Assert.False(filters.IsCustomRange);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Quick_span_inclusive_examples_match_calendar_days()
    {
        var filters = new FilterStateService();
        var vm = new TimeRangePickerViewModel(filters, presets: null);
        vm.OpenCustomPanelCommand.Execute(null);

        var cases = new (string Start, int Days, string Expected)[]
        {
            ("2026-12-28", 7, "2027-01-03"),
            ("2026-02-01", 30, "2026-03-02"),
            ("2023-12-31", 90, "2024-03-29"),
        };

        foreach (var (startText, days, expected) in cases)
        {
            vm.DraftFromText = startText;
            vm.DraftToText = startText;
            switch (days)
            {
                case 7:
                    vm.ExtendSpan7Command.Execute(null);
                    break;
                case 30:
                    vm.ExtendSpan30Command.Execute(null);
                    break;
                case 90:
                    vm.ExtendSpan90Command.Execute(null);
                    break;
                default:
                    throw new InvalidOperationException($"unexpected span {days}");
            }

            Assert.Equal(expected, vm.DraftToText);
            Assert.Equal(
                DateTime.ParseExact(expected, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                vm.DraftToDate);
            Assert.Equal(
                DateTime.ParseExact(startText, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                vm.DraftFromDate);
        }

        // 始终只改草稿，不切档。
        Assert.False(filters.IsCustomRange);
    }

    [AvaloniaFact]
    public void Three_year_draft_updates_visible_months_without_stalling()
    {
        var (window, picker, vm, _, query) = CreateHost(
            TimeRangeOption.Last30Days, withQuery: true, daily: RecentDays(30));

        var flyout = OpenPanel(picker);
        var callsBefore = query!.DailyCalls;
        var calendar = Find<DualMonthCalendar>(flyout, "RangeCalendar");

        var start = new DateTime(2023, 1, 1);
        var end = new DateTime(2025, 12, 31);
        vm.SetDraftFromTimeline(start, end);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        // 3 年区间：只同步可见两个月（84 格），不按天数 Clear+AddRange。
        Assert.Equal(new DateTime(2023, 1, 1), calendar.DisplayMonth);
        Assert.Contains("range-start", FindDayButton(calendar, start).Classes);

        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < 300; i++)
        {
            end = end.AddDays(-1);
            vm.SetDraftFromTimeline(start, end);
        }

        stopwatch.Stop();
        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(5),
            $"300 次按天草稿更新耗时 {stopwatch.Elapsed.TotalMilliseconds:0}ms，疑似按区间天数同步");
        Assert.Equal(callsBefore, query.DailyCalls); // 拖动不查库
        Assert.True(flyout.IsOpen);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Quick_span_clamps_at_datetime_max_without_throwing()
    {
        var filters = new FilterStateService();
        var vm = new TimeRangePickerViewModel(filters, presets: null);
        vm.OpenCustomPanelCommand.Execute(null);

        vm.DraftFromText = "9999-12-31";
        vm.DraftToText = "9999-12-31";
        Assert.True(vm.CanExtendSpan);

        vm.ExtendSpan7Command.Execute(null); // 不得抛 ArgumentOutOfRangeException

        Assert.Equal(DateTime.MaxValue.Date, vm.DraftFromDate);
        Assert.Equal(DateTime.MaxValue.Date, vm.DraftToDate);
        Assert.Equal("9999-12-31", vm.DraftToText);
        Assert.True(vm.CanApplyCustom);
        Assert.False(filters.IsCustomRange);
    }

    [AvaloniaFact]
    public void Calendar_keyboard_clamps_at_datetime_boundaries()
    {
        var (window, picker, vm, _, _) = CreateHost();
        var flyout = OpenPanel(picker);
        var calendar = Find<DualMonthCalendar>(flyout, "RangeCalendar");
        var prevButton = calendar.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Name == "PreviousMonthsButton");
        var nextButton = calendar.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Name == "NextMonthsButton");

        // 下界：0001-01-01 上按 ←/↑/PageUp 不得抛越界异常。
        vm.DraftFromText = "0001-01-01";
        vm.DraftToText = "0001-01-01";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Assert.Equal(DateTime.MinValue.Date, calendar.DisplayMonth);

        // 下界按钮口径：Prev 置灰，Next 可用；真实点击置灰的 Prev 不翻月（按钮路径）。
        Assert.False(prevButton.IsEnabled);
        Assert.True(nextButton.IsEnabled);
        Assert.Equal(
            Translations.Instance.TimeRangeCalendarPreviousMonths,
            AutomationProperties.GetName(prevButton));
        Assert.Equal(
            Translations.Instance.TimeRangeCalendarNextMonths,
            AutomationProperties.GetName(nextButton));
        ClickControl(window, prevButton);
        Assert.Equal(DateTime.MinValue.Date, calendar.DisplayMonth);

        DayButtons(calendar).First(b => (DateTime)b.Tag! == DateTime.MinValue).Focus();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, "ArrowLeft");
        window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, "ArrowUp");
        window.KeyPress(Key.PageUp, RawInputModifiers.None, PhysicalKey.PageUp, string.Empty);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(DateTime.MinValue.Date, calendar.DisplayMonth);
        var minFocused = Assert.IsType<Button>(FocusManagerOf(calendar)!.GetFocusedElement());
        Assert.Equal(DateTime.MinValue.Date, ((DateTime)minFocused.Tag!).Date);

        // 上界：9999-12-31 上按 →/↓/PageDown 同样夹紧不抛。
        // N5：左月不能再停在 9999-12（否则右月也会是 9999-12）——夹到 9999-11，显示 Nov/Dec 9999。
        vm.DraftFromText = "9999-12-31";
        vm.DraftToText = "9999-12-31";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Assert.Equal(new DateTime(9999, 11, 1), calendar.DisplayMonth);
        var rightHeaderAtMax = calendar.GetVisualDescendants().OfType<TextBlock>()
            .Single(t => t.Name == "RightHeader");
        Assert.Equal(
            new DateTime(9999, 12, 1).ToString("Y", CultureInfo.CurrentCulture),
            rightHeaderAtMax.Text);

        // 上界按钮口径：Next 置灰、Prev 可用；真实点击置灰的 Next 不翻月（按钮路径）。
        Assert.False(nextButton.IsEnabled);
        Assert.True(prevButton.IsEnabled);
        ClickControl(window, nextButton);
        Assert.Equal(new DateTime(9999, 11, 1), calendar.DisplayMonth);

        DayButtons(calendar).First(b => (DateTime)b.Tag! == DateTime.MaxValue.Date).Focus();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, "ArrowRight");
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, "ArrowDown");
        window.KeyPress(Key.PageDown, RawInputModifiers.None, PhysicalKey.PageDown, string.Empty);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(new DateTime(9999, 11, 1), calendar.DisplayMonth);
        var maxFocused = Assert.IsType<Button>(FocusManagerOf(calendar)!.GetFocusedElement());
        Assert.Equal(DateTime.MaxValue.Date, ((DateTime)maxFocused.Tag!).Date);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Language_switch_while_flyout_closed_refreshes_calendar_aria()
    {
        var original = Translations.Instance.CurrentLanguage;
        try
        {
            var (window, picker, _, _, _) = CreateHost();
            var flyout = OpenPanel(picker);
            var calendar = Find<DualMonthCalendar>(flyout, "RangeCalendar");
            var before = Translations.Instance.TimeRangeCalendarPreviousMonths;
            Assert.Equal(before, AutomationProperties.GetName(ButtonByName(calendar, "PreviousMonthsButton")));

            // 弹层关闭期间切语言（控件已 Detach，订阅解除）→ 重开必须补一次重译。
            flyout.Hide();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Translations.Instance.SetLanguage(AppLanguage.English);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            var reopened = OpenPanel(picker);
            var calendar2 = Find<DualMonthCalendar>(reopened, "RangeCalendar");
            var english = Translations.Instance.TimeRangeCalendarPreviousMonths;
            Assert.NotEqual(before, english);
            Assert.Equal(english, AutomationProperties.GetName(ButtonByName(calendar2, "PreviousMonthsButton")));
            Assert.Equal(
                Translations.Instance.TimeRangeCalendarNextMonths,
                AutomationProperties.GetName(ButtonByName(calendar2, "NextMonthsButton")));

            window.Close();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            Translations.Instance.SetLanguage(original);
        }
    }

    [AvaloniaFact]
    public async Task Real_initial_focus_tabs_forward_and_back_across_quick_spans_calendar_timeline_actions()
    {
        var (window, picker, vm, _, _) = CreateHost(
            TimeRangeOption.Last30Days, withQuery: true, daily: RecentDays(30));

        var flyout = OpenPanel(picker);
        await vm.EnsureTimelineLoadedAsync();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var calendar = Find<DualMonthCalendar>(flyout, "RangeCalendar");
        var timeline = Find<DateRangeTimeline>(flyout, "RangeTimeline");
        var fromBox = Find<TextBox>(flyout, "CustomFromBox");
        var toBox = Find<TextBox>(flyout, "CustomToBox");
        var quick7 = Find<Button>(flyout, "QuickSpan7Button");
        var quick30 = Find<Button>(flyout, "QuickSpan30Button");
        var quick90 = Find<Button>(flyout, "QuickSpan90Button");
        var back = Find<Button>(flyout, "CustomBackButton");
        var cancel = Find<Button>(flyout, "CustomCancelButton");
        var apply = Find<Button>(flyout, "CustomApplyButton");

        // F6：不手动 Focus——打开面板时代码后置把焦点 post 到开始日期框，先验证真实初始焦点。
        Assert.Same(fromBox, FocusManagerOf(fromBox)!.GetFocusedElement());

        // 正向：From → To → +7 → +30 → +90。
        AssertNextTab(window, toBox, "开始日期框");
        AssertNextTab(window, quick7, "结束日期框");
        AssertNextTab(window, quick30, "+7");
        AssertNextTab(window, quick90, "+30");

        // 反向：Shift+Tab 从 +90 回到 +30，再正向回到 +90（与正向对称、无键盘陷阱）。
        window.KeyPress(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, "\t");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Same(quick30, FocusManagerOf(quick30)!.GetFocusedElement());
        AssertNextTab(window, quick90, "+30");

        // 日历 Once 组：Tab 进去落在真实日期 Button 上。
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var focusedDay = Assert.IsType<Button>(FocusManagerOf(calendar)!.GetFocusedElement());
        Assert.IsType<DateTime>(focusedDay.Tag);
        Assert.Contains(focusedDay, DayButtons(calendar));

        // 离开日历组到时间轴。
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Same(timeline, FocusManagerOf(timeline)!.GetFocusedElement());

        // 继续：时间轴 → 取消 → 应用。
        AssertNextTab(window, cancel, "时间轴");
        AssertNextTab(window, apply, "取消按钮");

        // 弹层是独立焦点域（Avalonia Popup）：Tab 越过最后一个「应用」后回到面板首个控件
        // （返回）——这是包含式循环，不是键盘陷阱；键盘出口是 Esc（下面验证，档位清单仍开）。
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Same(back, FocusManagerOf(back)!.GetFocusedElement());

        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "\u001b");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.False(vm.IsCustomPanelOpen);
        Assert.True(flyout.IsOpen);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    private static void AssertNextTab(Window window, Control expected, string previous)
    {
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var focused = TopLevel.GetTopLevel(expected)?.FocusManager?.GetFocusedElement();
        Assert.True(
            ReferenceEquals(expected, focused),
            $"在{previous}上按 Tab 应落到 {expected.Name}，实际是 {focused?.GetType().Name ?? "null"}");
    }

    [AvaloniaFact]
    public void Month_arrows_shift_both_months_by_one()
    {
        var (window, picker, vm, _, _) = CreateHost();

        var flyout = OpenPanel(picker);
        var calendar = Find<DualMonthCalendar>(flyout, "RangeCalendar");
        RevealMonth(vm, calendar, new DateTime(2026, 11, 1));

        var leftHeader = calendar.GetVisualDescendants().OfType<TextBlock>()
            .Single(t => t.Name == "LeftHeader");
        var rightHeader = calendar.GetVisualDescendants().OfType<TextBlock>()
            .Single(t => t.Name == "RightHeader");
        Assert.Equal(new DateTime(2026, 11, 1).ToString("Y", CultureInfo.CurrentCulture), leftHeader.Text);
        Assert.Equal(new DateTime(2026, 12, 1).ToString("Y", CultureInfo.CurrentCulture), rightHeader.Text);

        // 表头改栅格后，箭头仍是真实可点击按钮且无障碍名仍设置。
        var prevMonths = calendar.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Name == "PreviousMonthsButton");
        var nextMonths = calendar.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Name == "NextMonthsButton");
        Assert.Equal(
            Translations.Instance.TimeRangeCalendarPreviousMonths,
            AutomationProperties.GetName(prevMonths));
        Assert.Equal(
            Translations.Instance.TimeRangeCalendarNextMonths,
            AutomationProperties.GetName(nextMonths));
        Assert.True(prevMonths.IsEnabled);
        Assert.True(nextMonths.IsEnabled);

        ClickControl(window,
            calendar.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "NextMonthsButton"));

        // 箭头只滑一个月：保留一个重叠月（原右月变成新左月）。
        Assert.Equal(new DateTime(2026, 12, 1), calendar.DisplayMonth);
        Assert.Equal(new DateTime(2026, 12, 1).ToString("Y", CultureInfo.CurrentCulture), leftHeader.Text);
        Assert.Equal(new DateTime(2027, 1, 1).ToString("Y", CultureInfo.CurrentCulture), rightHeader.Text);
        // 翻月不动选区。
        Assert.Equal(new DateTime(2026, 11, 1), vm.DraftFromDate);

        ClickControl(window,
            calendar.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PreviousMonthsButton"));

        Assert.Equal(new DateTime(2026, 11, 1), calendar.DisplayMonth);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTheory]
    [InlineData("zh-CN", AppLanguage.SimplifiedChinese)]
    [InlineData("ru-RU", AppLanguage.Russian)]
    [InlineData("de-DE", AppLanguage.German)]
    public void Month_headers_center_on_real_month_columns_and_clear_arrows_across_cultures(
        string cultureName, AppLanguage language)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        var originalLanguage = Translations.Instance.CurrentLanguage;
        var culture = new CultureInfo(cultureName);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        Translations.Instance.SetLanguage(language);
        try
        {
            var (window, picker, vm, _, _) = CreateHost();
            var flyout = OpenPanel(picker);
            var calendar = Find<DualMonthCalendar>(flyout, "RangeCalendar");

            // 固定到 11 月：让 ru/de 的长月名参与排版（不靠当前月份的偶然宽度）。
            var first = new DateTime(2026, 11, 1);
            RevealMonth(vm, calendar, first);

            var leftHeader = calendar.GetVisualDescendants().OfType<TextBlock>()
                .Single(t => t.Name == "LeftHeader");
            var rightHeader = calendar.GetVisualDescendants().OfType<TextBlock>()
                .Single(t => t.Name == "RightHeader");
            var leftMonth = calendar.GetVisualDescendants().OfType<StackPanel>()
                .Single(s => s.Name == "LeftMonthPanel");
            var rightMonth = calendar.GetVisualDescendants().OfType<StackPanel>()
                .Single(s => s.Name == "RightMonthPanel");
            var prev = calendar.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Name == "PreviousMonthsButton");
            var next = calendar.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Name == "NextMonthsButton");

            // 表头文本必须真是当前文化的月名（长语种也走同一栅格）。
            Assert.Equal(first.ToString("Y", culture), leftHeader.Text);
            Assert.Equal(first.AddMonths(1).ToString("Y", culture), rightHeader.Text);

            // F4：用真实控件中心断言（不写死 132/18 等常量），两侧都测，容差 2 DIP。
            Assert.InRange(
                Math.Abs(CenterX(leftHeader, calendar) - CenterX(leftMonth, calendar)),
                0,
                2);
            Assert.InRange(
                Math.Abs(CenterX(rightHeader, calendar) - CenterX(rightMonth, calendar)),
                0,
                2);

            // 长月名不得压到贴边箭头：表头文本矩形与箭头矩形不相交。
            Assert.False(BoundsIn(leftHeader, calendar).Intersects(BoundsIn(prev, calendar)));
            Assert.False(BoundsIn(rightHeader, calendar).Intersects(BoundsIn(next, calendar)));

            // 箭头仍带无障碍名（长语种切换后也生效）。
            Assert.Equal(
                Translations.Instance.TimeRangeCalendarPreviousMonths,
                AutomationProperties.GetName(prev));
            Assert.Equal(
                Translations.Instance.TimeRangeCalendarNextMonths,
                AutomationProperties.GetName(next));

            // 长语种提示与快捷跨度同一行时不被截断：自然文本宽 ≤ 分配到的宽度。
            var hint = calendar.GetVisualDescendants().OfType<TextBlock>()
                .Concat(((Control)flyout.Content!).GetVisualDescendants().OfType<TextBlock>())
                .First(t => t.Text == Translations.Instance.TimeRangeCustomDateFormatHint);
            Assert.True(
                NaturalTextWidth(hint) <= hint.Bounds.Width + 1,
                $"提示文本自然宽 {NaturalTextWidth(hint):0.#} 超过可用宽 {hint.Bounds.Width:0.#}（{cultureName}）");

            window.Close();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            Translations.Instance.SetLanguage(originalLanguage);
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    private static double CenterX(Control control, Control coordinateRoot)
    {
        var center = control.TranslatePoint(
            new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), coordinateRoot);
        Assert.NotNull(center);
        return center!.Value.X;
    }

    private static Rect BoundsIn(Control control, Control coordinateRoot)
    {
        var origin = control.TranslatePoint(default, coordinateRoot);
        Assert.NotNull(origin);
        return new Rect(origin!.Value, control.Bounds.Size);
    }

    private static double NaturalTextWidth(TextBlock source)
    {
        var probe = new TextBlock
        {
            Text = source.Text,
            FontFamily = source.FontFamily,
            FontSize = source.FontSize,
            FontWeight = source.FontWeight,
            FontStyle = source.FontStyle,
            FontStretch = source.FontStretch,
        };
        probe.Measure(Size.Infinity);
        return probe.DesiredSize.Width;
    }

    [AvaloniaFact]
    public void Keyboard_arrows_move_focus_enter_selects_and_page_down_flips_months()
    {
        var (window, picker, vm, _, _) = CreateHost();

        var flyout = OpenPanel(picker);
        var calendar = Find<DualMonthCalendar>(flyout, "RangeCalendar");
        RevealMonth(vm, calendar, new DateTime(2026, 11, 1));

        var tenth = FindDayButton(calendar, new DateTime(2026, 11, 10));
        tenth.Focus();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Same(tenth, FocusManagerOf(calendar)!.GetFocusedElement());

        // 方向键在日期格子间移动焦点（真实键盘管线）。
        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, "ArrowRight");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var focused = Assert.IsType<Button>(FocusManagerOf(calendar)!.GetFocusedElement());
        Assert.Equal(new DateTime(2026, 11, 11), ((DateTime)focused.Tag!).Date);

        // Enter 选起点，再移动 + Enter 补齐成段（不触发面板提交）。
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(new DateTime(2026, 11, 11), vm.DraftFromDate);
        Assert.Equal(new DateTime(2026, 11, 11), vm.DraftToDate);
        Assert.True(flyout.IsOpen);

        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, "ArrowRight");
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(new DateTime(2026, 11, 11), vm.DraftFromDate);
        Assert.Equal(new DateTime(2026, 11, 12), vm.DraftToDate);
        Assert.True(flyout.IsOpen);

        // PageDown 整体翻两个月，并把焦点带到同一日号。
        window.KeyPress(Key.PageDown, RawInputModifiers.None, PhysicalKey.PageDown, string.Empty);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(new DateTime(2027, 1, 1), calendar.DisplayMonth);
        var afterPage = Assert.IsType<Button>(FocusManagerOf(calendar)!.GetFocusedElement());
        Assert.Equal(new DateTime(2027, 1, 12), ((DateTime)afterPage.Tag!).Date);

        // 日期格子的无障碍名可读（长日期，当前区域格式）。
        Assert.Equal(
            new DateTime(2027, 1, 12).ToString("D", CultureInfo.CurrentCulture),
            Avalonia.Automation.AutomationProperties.GetName(afterPage));

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Quick_span_buttons_extend_from_start_inclusively_without_querying()
    {
        var (window, picker, vm, filters, query) = CreateHost(
            TimeRangeOption.Last30Days, withQuery: true, daily: RecentDays(30));

        var flyout = OpenPanel(picker);
        await vm.EnsureTimelineLoadedAsync();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var start = vm.DraftFromDate!.Value.Date;
        var callsAfterLoad = query!.DailyCalls;
        var querySignals = 0;
        filters.PropertyChanged += (_, e) =>
        {
            if (FilterStateService.AffectsQueries(e.PropertyName))
            {
                querySignals++;
            }
        };

        Assert.Equal(
            string.Format(Translations.Instance.TimeRangeQuickSpanFormat, 7),
            Find<Button>(flyout, "QuickSpan7Button").Content);

        // +7 含端点：终点 = 起点 + 6。
        ClickControl(window, Find<Button>(flyout, "QuickSpan7Button"));
        Assert.Equal(start, vm.DraftFromDate);
        Assert.Equal(start.AddDays(6), vm.DraftToDate);
        Assert.Equal(start.AddDays(6).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), vm.DraftToText);

        // +30 → 起点 + 29；+90 → 起点 + 89。
        ClickControl(window, Find<Button>(flyout, "QuickSpan30Button"));
        Assert.Equal(start.AddDays(29), vm.DraftToDate);

        ClickControl(window, Find<Button>(flyout, "QuickSpan90Button"));
        Assert.Equal(start, vm.DraftFromDate);
        Assert.Equal(start.AddDays(89), vm.DraftToDate);
        Assert.Equal(
            start.AddDays(89).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            vm.DraftToText);

        // 只改草稿：不切档、不查库、不发查询信号。
        Assert.False(filters.IsCustomRange);
        Assert.Equal(callsAfterLoad, query.DailyCalls);
        Assert.Equal(0, querySignals);
        Assert.True(flyout.IsOpen);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Quick_span_buttons_disabled_when_start_is_empty()
    {
        var (window, picker, vm, _, _) = CreateHost();

        var flyout = OpenPanel(picker);
        vm.DraftFromText = string.Empty;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Null(vm.DraftFromDate);
        Assert.False(vm.CanExtendSpan);
        Assert.False(vm.ExtendSpan7Command.CanExecute(null));
        Assert.False(vm.ExtendSpan30Command.CanExecute(null));
        Assert.False(vm.ExtendSpan90Command.CanExecute(null));
        Assert.False(Find<Button>(flyout, "QuickSpan7Button").IsEffectivelyEnabled);

        var before = vm.DraftToDate;
        ClickControl(window, Find<Button>(flyout, "QuickSpan7Button"));
        Assert.Null(vm.DraftFromDate);
        Assert.Equal(before, vm.DraftToDate);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Widened_dual_month_panel_is_not_clipped_including_validation_state()
    {
        var (window, picker, vm, _, _) = CreateHost(
            TimeRangeOption.Last30Days, withQuery: true, daily: RecentDays(30));

        var flyout = OpenPanel(picker);
        await vm.EnsureTimelineLoadedAsync();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var panel = Find<StackPanel>(flyout, "CustomPanel");
        var presenter = panel.GetVisualAncestors().OfType<FlyoutPresenter>().First();
        var calendar = Find<DualMonthCalendar>(flyout, "RangeCalendar");

        // 双月并排需要约 540 DIP；弹层 MaxWidth 580（面板 + 上下左右 padding 20）。
        Assert.InRange(panel.Bounds.Width, 530, 550);
        Assert.InRange(presenter.Bounds.Width, panel.Bounds.Width, 581);
        // 日历不能被压到单月最小宽以下，也不能横向越出弹层：两个月边缘都要在 Presenter 内。
        Assert.InRange(calendar.Bounds.Width, 480, panel.Bounds.Width + 1);
        var leftMonthPanel = calendar.GetVisualDescendants().OfType<StackPanel>()
            .Single(s => s.Name == "LeftMonthPanel");
        var rightMonthPanel = calendar.GetVisualDescendants().OfType<StackPanel>()
            .Single(s => s.Name == "RightMonthPanel");
        foreach (var monthPanel in new[] { leftMonthPanel, rightMonthPanel })
        {
            var origin = monthPanel.TranslatePoint(default, presenter);
            Assert.NotNull(origin);
            Assert.True(origin!.Value.X >= -1.5,
                $"月份面板左缘 {origin.Value.X:0.#} 越出弹层");
            Assert.True(origin.Value.X + monthPanel.Bounds.Width <= presenter.Bounds.Width + 1.5,
                $"月份面板右缘 {origin.Value.X + monthPanel.Bounds.Width:0.#} 超出弹层 {presenter.Bounds.Width:0.#}");
        }

        var panelOrigin = panel.TranslatePoint(default, presenter);
        Assert.NotNull(panelOrigin);
        Assert.True(panelOrigin!.Value.Y >= -1.5);

        // 空白日期格禁用：屏幕阅读器/键盘不遍历无名空按钮。
        var allDayButtons = calendar.GetVisualDescendants().OfType<Button>()
            .Where(b => b.Classes.Contains("cal-day"))
            .ToList();
        Assert.Contains(allDayButtons, b => b.Tag is null);
        Assert.All(
            allDayButtons.Where(b => b.Tag is null),
            b => Assert.False(b.IsEnabled));

        // 两个月份头都渲染出来，月份名取当前 CultureInfo。
        var headers = calendar.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.Name is "LeftHeader" or "RightHeader")
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(2, headers.Count);
        Assert.Equal(calendar.DisplayMonth.ToString("Y", CultureInfo.CurrentCulture), headers[0].Text);
        Assert.Equal(calendar.DisplayMonth.AddMonths(1).ToString("Y", CultureInfo.CurrentCulture), headers[1].Text);

        // 今天描边高亮（预填窗口包含今天，今天应落在可视双月内）。
        var todayButton = FindDayButton(calendar, DateTime.Today);
        Assert.Contains("today", todayButton.Classes);

        // 校验态：倒置日期出现错误行后，面板加宽也不得把「应用」挤出弹层。
        Find<TextBox>(flyout, "CustomFromBox").Text = "2026-12-10";
        Find<TextBox>(flyout, "CustomToBox").Text = "2026-12-01";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.False(vm.TryApplyCustom());
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Assert.True(vm.HasValidationError);

        Assert.InRange(panel.DesiredSize.Height, 0, 640);
        Assert.InRange(presenter.Bounds.Height, 0, 660);

        var applyButton = Find<Button>(flyout, "CustomApplyButton");
        var applyBottom = applyButton.TranslatePoint(
            new Point(0, applyButton.Bounds.Height), presenter);
        Assert.NotNull(applyBottom);
        Assert.True(
            applyBottom!.Value.Y <= presenter.Bounds.Height + 1.5,
            $"校验态「应用」底部 {applyBottom.Value.Y:0.#} 超出弹层 {presenter.Bounds.Height:0.#}");
        var applyRight = applyButton.TranslatePoint(
            new Point(applyButton.Bounds.Width, 0), presenter);
        Assert.NotNull(applyRight);
        Assert.True(
            applyRight!.Value.X <= presenter.Bounds.Width + 1.5,
            $"「应用」右侧 {applyRight.Value.X:0.#} 超出弹层 {presenter.Bounds.Width:0.#}");

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }
}
