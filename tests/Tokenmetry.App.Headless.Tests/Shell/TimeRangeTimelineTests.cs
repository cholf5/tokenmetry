using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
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
/// 数据密度时间轴（P2）的 headless 交互契约：真实指针管线拖动手柄只改草稿（不查库、不切档）、
/// 键盘 ←/→/Shift 移动选区、空数据态、应用仍只发一轮查询信号、面板不被弹层裁切。
/// </summary>
public class TimeRangeTimelineTests
{
    private sealed class FakeQueryService : IUsageQueryService
    {
        public int DailyCalls { get; private set; }

        public IReadOnlyList<DailyUsagePoint> Daily { get; set; } = [];

        public Task<IReadOnlyList<DailyUsagePoint>> GetDailySeriesAsync(UsageQueryFilter filter, CancellationToken ct = default)
        {
            DailyCalls++;
            return Task.FromResult(Daily);
        }

        public Task<UsageKpiResult> GetKpiAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult(new UsageKpiResult());

        public Task<IReadOnlyList<DimensionUsageRow>> GetAgentBreakdownAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DimensionUsageRow>>([]);

        public Task<IReadOnlyList<DimensionUsageRow>> GetModelBreakdownAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DimensionUsageRow>>([]);

        public Task<IReadOnlyList<string>> GetRawModelNamesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<DimensionUsageRow>> GetProjectBreakdownAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DimensionUsageRow>>([]);

        public Task<SessionListResult> GetSessionsAsync(SessionListQuery query, CancellationToken ct = default) =>
            Task.FromResult(new SessionListResult());

        public Task<HourlyDistributionResult> GetHourlyDistributionAsync(UsageQueryFilter filter, CancellationToken ct = default) =>
            Task.FromResult(new HourlyDistributionResult());
    }

    private static DailyUsagePoint Point(int year, int month, int day, long tokens) => new()
    {
        Day = new DateOnly(year, month, day).ToString("yyyy-MM-dd"),
        TotalTokens = tokens,
        HasData = true,
    };

    /// <summary>最近 N 天（含今天）的固定用量序列：相对档预填窗口正好等于数据范围，手柄落在域边界。</summary>
    private static List<DailyUsagePoint> RecentDays(int days)
    {
        var today = DateTime.Today;
        return Enumerable.Range(0, days)
            .Select(i => Point(
                today.AddDays(i - (days - 1)).Year,
                today.AddDays(i - (days - 1)).Month,
                today.AddDays(i - (days - 1)).Day,
                1_000 + (i * 100)))
            .ToList();
    }

    private static (Window Window, TimeRangePicker Picker, TimeRangePickerViewModel Vm, FilterStateService Filters, FakeQueryService Query)
        CreateHost(IReadOnlyList<DailyUsagePoint> daily, TimeRangeOption? range = null)
    {
        var filters = new FilterStateService();
        if (range is null)
        {
            filters.CustomFromDate = new DateTimeOffset(2025, 12, 1, 0, 0, 0, TimeSpan.Zero);
            filters.CustomToDate = new DateTimeOffset(2026, 1, 31, 0, 0, 0, TimeSpan.Zero);
            filters.TimeRange = TimeRangeOption.Custom;
        }
        else
        {
            filters.TimeRange = range;
        }

        var query = new FakeQueryService { Daily = daily };
        var vm = new TimeRangePickerViewModel(filters, presets: null, usageQuery: query);
        var picker = new TimeRangePicker { DataContext = vm };
        var window = new TestWindow { Content = picker };
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return (window, picker, vm, filters, query);
    }

    private static Flyout OpenFlyout(TimeRangePicker picker)
    {
        var button = picker.GetVisualDescendants().OfType<DropDownButton>().Single();
        var flyout = Assert.IsType<Flyout>(button.Flyout);
        flyout.ShowAt(button);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return flyout;
    }

    private static DateRangeTimeline OpenTimeline(Flyout flyout)
    {
        var panel = (Control)flyout.Content!;
        var customButton = panel.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CustomRangeButton");
        customButton.Command!.Execute(null);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var timeline = panel.GetVisualDescendants().OfType<DateRangeTimeline>().Single(c => c.Name == "RangeTimeline");
        Assert.True(timeline.IsVisible);
        Assert.True(timeline.Bounds.Width > 0, "时间轴应已布局");
        return timeline;
    }

    private static T Find<T>(Flyout flyout, string name) where T : Control =>
        ((Control)flyout.Content!).GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    [AvaloniaFact]
    public async Task Dragging_end_handle_updates_draft_without_query_then_apply_commits_once()
    {
        var (window, picker, vm, filters, query) = CreateHost(RecentDays(30), TimeRangeOption.Last30Days);

        var flyout = OpenFlyout(picker);
        var timeline = OpenTimeline(flyout);
        await vm.EnsureTimelineLoadedAsync();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        Assert.Equal(1, query.DailyCalls);

        var domainStart = DateOnly.FromDateTime(vm.TimelineDomainStart!.Value);
        var domainEnd = DateOnly.FromDateTime(vm.TimelineDomainEnd!.Value);
        var totalDays = domainEnd.DayNumber - domainStart.DayNumber + 1;
        var innerWidth = timeline.Bounds.Width - (DateRangeTimeline.HorizontalPadding * 2);
        var originalFrom = vm.DraftFromDate!.Value.Date;
        var originalTo = vm.DraftToDate!.Value.Date;
        var endIndex = DateOnly.FromDateTime(originalTo).DayNumber - domainStart.DayNumber;
        var handleX = DateRangeTimeline.XForBoundary(endIndex + 1, domainStart, totalDays, innerWidth);
        var midY = timeline.Bounds.Height / 2;
        var startPoint = timeline.TranslatePoint(new Point(handleX, midY), window);
        Assert.NotNull(startPoint);

        // 终点手柄向左拖 3 天的像素距离（真实指针管线 + 指针捕获）。
        var dragDistance = innerWidth * 3 / totalDays;
        var endPoint = timeline.TranslatePoint(new Point(handleX - dragDistance, midY), window);
        Assert.NotNull(endPoint);

        window.MouseDown(startPoint!.Value, MouseButton.Left);
        window.MouseMove(endPoint!.Value);
        window.MouseUp(endPoint.Value, MouseButton.Left);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(originalFrom, vm.DraftFromDate);
        Assert.True(vm.DraftToDate < originalTo, "拖动终点手柄应把结束日期左移");
        Assert.InRange((originalTo - vm.DraftToDate!.Value.Date).Days, 2, 4);
        Assert.Equal(1, query.DailyCalls); // 拖动不查库
        Assert.False(filters.IsCustomRange); // 草稿未提交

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

        Assert.Equal(1, querySignals); // 应用仍是原子提交：单轮查询信号
        Assert.True(filters.IsCustomRange);
        Assert.Equal(1, query.DailyCalls);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Keyboard_arrows_move_start_and_shift_arrows_move_end()
    {
        var (window, picker, vm, filters, query) = CreateHost(RecentDays(30), TimeRangeOption.Last30Days);

        var flyout = OpenFlyout(picker);
        var timeline = OpenTimeline(flyout);
        await vm.EnsureTimelineLoadedAsync();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        // 缩到中间 20 天，保留两侧余量让 ←/→ 有移动空间。
        var today = DateTime.Today;
        vm.SetDraftFromTimeline(today.AddDays(-24), today.AddDays(-5));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        // 真实指针点击把焦点落到时间轴（弹层内焦点），再走真实键盘管线。
        var center = timeline.TranslatePoint(
            new Point(timeline.Bounds.Width / 2, timeline.Bounds.Height / 2), window);
        Assert.NotNull(center);
        window.MouseDown(center!.Value, MouseButton.Left);
        window.MouseUp(center.Value, MouseButton.Left);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(timeline.IsFocused, "点击时间轴后应获得键盘焦点");

        var from = vm.DraftFromDate!.Value.Date;
        var to = vm.DraftToDate!.Value.Date;

        window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, "ArrowLeft");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(from.AddDays(-1), vm.DraftFromDate);

        window.KeyPress(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, "ArrowRight");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(to.AddDays(1), vm.DraftToDate);

        Assert.Equal(vm.DraftFromDate!.Value.ToString("yyyy-MM-dd"), vm.DraftFromText);
        Assert.Equal(1, query.DailyCalls);
        Assert.False(filters.IsCustomRange);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Empty_data_shows_empty_state_without_crashing()
    {
        var (window, picker, vm, _, _) = CreateHost([]);

        var flyout = OpenFlyout(picker);
        var timeline = OpenTimeline(flyout);
        await vm.EnsureTimelineLoadedAsync();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        Assert.True(timeline.IsEmpty);
        Assert.Empty(vm.TimelineBars);
        Assert.False(vm.IsTimelineLoading);
        Assert.Null(vm.TimelineDomainStart);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Custom_active_multi_move_never_emits_query_signals_and_apply_emits_one()
    {
        var daily = Enumerable.Range(0, 20)
            .Select(i => Point(2025, 12, 5 + i, 1_000))
            .ToList();
        var (window, picker, vm, filters, query) = CreateHost(daily); // 自定义档生效（2025-12-01..2026-01-31）

        var flyout = OpenFlyout(picker);
        var timeline = OpenTimeline(flyout);
        await vm.EnsureTimelineLoadedAsync();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Assert.True(filters.IsCustomRange);
        Assert.Equal(1, query.DailyCalls);

        var filterFrom = filters.CustomFromDate;
        var filterTo = filters.CustomToDate;
        var draftTo = vm.DraftToDate!.Value.Date;

        var querySignals = 0;
        filters.PropertyChanged += (_, e) =>
        {
            if (FilterStateService.AffectsQueries(e.PropertyName))
            {
                querySignals++;
            }
        };

        var domainStart = DateOnly.FromDateTime(vm.TimelineDomainStart!.Value);
        var domainEnd = DateOnly.FromDateTime(vm.TimelineDomainEnd!.Value);
        var totalDays = domainEnd.DayNumber - domainStart.DayNumber + 1;
        var innerWidth = timeline.Bounds.Width - (DateRangeTimeline.HorizontalPadding * 2);
        var endIndex = DateOnly.FromDateTime(draftTo).DayNumber - domainStart.DayNumber;
        var handleX = DateRangeTimeline.XForBoundary(endIndex + 1, domainStart, totalDays, innerWidth);
        var midY = timeline.Bounds.Height / 2;
        var startPoint = timeline.TranslatePoint(new Point(handleX, midY), window);
        Assert.NotNull(startPoint);

        window.MouseDown(startPoint!.Value, MouseButton.Left);

        // 连续多次 pointer move：每次只改 VM 草稿，绝不写 FilterState.CustomFrom/ToDate。
        Point? last = null;
        for (var step = 1; step <= 4; step++)
        {
            var x = handleX - (innerWidth * 2 * step / totalDays);
            var point = timeline.TranslatePoint(new Point(x, midY), window);
            Assert.NotNull(point);
            last = point;
            window.MouseMove(point!.Value);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }

        window.MouseUp(last!.Value, MouseButton.Left);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(0, querySignals);
        Assert.Equal(1, query.DailyCalls);
        Assert.Equal(filterFrom, filters.CustomFromDate);
        Assert.Equal(filterTo, filters.CustomToDate);
        Assert.True(vm.DraftToDate < draftTo);
        Assert.True(flyout.IsOpen);

        Find<Button>(flyout, "CustomApplyButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, querySignals); // 应用仍只发一轮查询信号
        Assert.Equal(1, query.DailyCalls); // 应用不会重查密度
        Assert.True(filters.IsCustomRange);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Capture_keeps_tracking_outside_and_release_clears_drag_state()
    {
        var daily = Enumerable.Range(0, 20)
            .Select(i => Point(2025, 12, 5 + i, 1_000))
            .ToList();
        var (window, picker, vm, _, _) = CreateHost(daily);

        var flyout = OpenFlyout(picker);
        var timeline = OpenTimeline(flyout);
        await vm.EnsureTimelineLoadedAsync();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var domainStart = DateOnly.FromDateTime(vm.TimelineDomainStart!.Value);
        var domainEnd = DateOnly.FromDateTime(vm.TimelineDomainEnd!.Value);
        var totalDays = domainEnd.DayNumber - domainStart.DayNumber + 1;
        var innerWidth = timeline.Bounds.Width - (DateRangeTimeline.HorizontalPadding * 2);
        var endIndex = DateOnly.FromDateTime(vm.DraftToDate!.Value).DayNumber - domainStart.DayNumber;
        var handleX = DateRangeTimeline.XForBoundary(endIndex + 1, domainStart, totalDays, innerWidth);
        var midY = timeline.Bounds.Height / 2;
        var startPoint = timeline.TranslatePoint(new Point(handleX, midY), window);
        Assert.NotNull(startPoint);
        var draftTo = vm.DraftToDate;

        window.MouseDown(startPoint!.Value, MouseButton.Left);

        // 拖出时间轴（窗口左上角）：指针捕获仍把 move 送给控件，选区按域边界收口。
        var outside = new Point(2, 2);
        window.MouseMove(outside);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.True(flyout.IsOpen, "拖出控件不应关闭弹层");
        Assert.NotEqual(draftTo, vm.DraftToDate);
        var afterDrag = vm.DraftToDate;

        window.MouseUp(outside, MouseButton.Left);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        // 释放后拖动态已清：再移动只更新悬停，不再改草稿。
        var inside = timeline.TranslatePoint(
            new Point(timeline.Bounds.Width / 2, timeline.Bounds.Height / 2), window);
        Assert.NotNull(inside);
        window.MouseMove(inside!.Value);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(afterDrag, vm.DraftToDate);
        Assert.True(flyout.IsOpen);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Keyboard_stays_within_domain_and_exposes_localized_automation_name()
    {
        var (window, picker, vm, _, query) = CreateHost(RecentDays(30), TimeRangeOption.Last30Days);

        var flyout = OpenFlyout(picker);
        var timeline = OpenTimeline(flyout);
        await vm.EnsureTimelineLoadedAsync();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var domainStart = DateOnly.FromDateTime(vm.TimelineDomainStart!.Value);
        var domainEnd = DateOnly.FromDateTime(vm.TimelineDomainEnd!.Value);
        vm.SetDraftFromTimeline(domainStart.ToDateTime(TimeOnly.MinValue), domainEnd.ToDateTime(TimeOnly.MinValue));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var center = timeline.TranslatePoint(
            new Point(timeline.Bounds.Width / 2, timeline.Bounds.Height / 2), window);
        Assert.NotNull(center);
        window.MouseDown(center!.Value, MouseButton.Left);
        window.MouseUp(center.Value, MouseButton.Left);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(timeline.IsFocused);

        // 起点已在域首：← 不越界；终点已在域尾：Shift+→ 不越界。
        window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, "ArrowLeft");
        window.KeyPress(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, "ArrowRight");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(domainStart.ToDateTime(TimeOnly.MinValue), vm.DraftFromDate);
        Assert.Equal(domainEnd.ToDateTime(TimeOnly.MinValue), vm.DraftToDate);
        Assert.Equal(1, query.DailyCalls);

        Assert.Equal(Translations.Instance.TimeRangeTimelineName, AutomationProperties.GetName(timeline));
        Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(timeline)));

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Zero_token_bars_render_without_division_errors()
    {
        var daily = Enumerable.Range(0, 20)
            .Select(i => Point(2025, 12, 5 + i, 0))
            .ToList();
        var (window, picker, vm, _, _) = CreateHost(daily);

        var flyout = OpenFlyout(picker);
        var timeline = OpenTimeline(flyout);
        await vm.EnsureTimelineLoadedAsync();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        Assert.NotEmpty(vm.TimelineBars);
        Assert.All(vm.TimelineBars, b => Assert.Equal(0, b.Tokens));
        Assert.False(timeline.IsEmpty);

        // 悬停触发一次带 max=0 的重绘（不得除零）。
        var hover = timeline.TranslatePoint(new Point(60, timeline.Bounds.Height / 2), window);
        Assert.NotNull(hover);
        window.MouseMove(hover!.Value);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Validation_error_state_keeps_apply_inside_flyout()
    {
        var (window, picker, vm, _, _) = CreateHost(RecentDays(30), TimeRangeOption.Last30Days);

        var flyout = OpenFlyout(picker);
        var timeline = OpenTimeline(flyout);
        await vm.EnsureTimelineLoadedAsync();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        // 倒置日期 → 校验文案可见（校验行常驻占高，不应把底部按钮挤出弹层）。
        Find<TextBox>(flyout, "CustomFromBox").Text = "2026-12-10";
        Find<TextBox>(flyout, "CustomToBox").Text = "2026-12-01";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.False(vm.TryApplyCustom()); // 触发校验展示（失焦/应用同语义）
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Assert.True(vm.HasValidationError);

        var panel = Find<StackPanel>(flyout, "CustomPanel");
        var presenter = panel.GetVisualAncestors().OfType<FlyoutPresenter>().First();
        // 面板 DesiredSize + 弹层上下 padding 20 必须落在 Flyout MaxHeight 内。
        Assert.InRange(panel.DesiredSize.Height, 0, 640);
        Assert.InRange(presenter.Bounds.Height, 0, 660);

        var applyButton = Find<Button>(flyout, "CustomApplyButton");
        var applyBottom = applyButton.TranslatePoint(new Point(0, applyButton.Bounds.Height), presenter);
        Assert.NotNull(applyBottom);
        Assert.True(
            applyBottom!.Value.Y <= presenter.Bounds.Height + 1.5,
            $"校验态「应用」底部 {applyBottom.Value.Y:0.#} 超出弹层 {presenter.Bounds.Height:0.#}");
        Assert.True(timeline.Bounds.Height > 0);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Tab_from_date_input_reaches_timeline()
    {
        var (window, picker, vm, _, _) = CreateHost(RecentDays(30), TimeRangeOption.Last30Days);

        var flyout = OpenFlyout(picker);
        var timeline = OpenTimeline(flyout);
        await vm.EnsureTimelineLoadedAsync();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var fromBox = Find<TextBox>(flyout, "CustomFromBox");
        var boxCenter = fromBox.TranslatePoint(
            new Point(fromBox.Bounds.Width / 2, fromBox.Bounds.Height / 2), window);
        Assert.NotNull(boxCenter);
        window.MouseDown(boxCenter!.Value, MouseButton.Left);
        window.MouseUp(boxCenter.Value, MouseButton.Left);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(fromBox.IsFocused, "点击开始日期输入框应先获得焦点");

        var reached = false;
        for (var i = 0; i < 12 && !reached; i++)
        {
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            reached = timeline.IsFocused;
        }

        var focused = TopLevel.GetTopLevel(timeline)?.FocusManager?.GetFocusedElement();
        Assert.Same(timeline, focused);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Dragging_start_handle_moves_only_start()
    {
        var (window, picker, vm, _, query) = CreateHost(RecentDays(30), TimeRangeOption.Last30Days);

        var flyout = OpenFlyout(picker);
        var timeline = OpenTimeline(flyout);
        await vm.EnsureTimelineLoadedAsync();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var today = DateTime.Today;
        vm.SetDraftFromTimeline(today.AddDays(-24), today.AddDays(-5));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var domainStart = DateOnly.FromDateTime(vm.TimelineDomainStart!.Value);
        var domainEnd = DateOnly.FromDateTime(vm.TimelineDomainEnd!.Value);
        var totalDays = domainEnd.DayNumber - domainStart.DayNumber + 1;
        var innerWidth = timeline.Bounds.Width - (DateRangeTimeline.HorizontalPadding * 2);
        var startIndex = DateOnly.FromDateTime(vm.DraftFromDate!.Value).DayNumber - domainStart.DayNumber;
        var handleX = DateRangeTimeline.XForBoundary(startIndex, domainStart, totalDays, innerWidth);
        var midY = timeline.Bounds.Height / 2;
        var startPoint = timeline.TranslatePoint(new Point(handleX, midY), window);
        Assert.NotNull(startPoint);
        var originalFrom = vm.DraftFromDate!.Value.Date;
        var originalTo = vm.DraftToDate!.Value.Date;

        var targetX = handleX + (innerWidth * 2 / totalDays);
        var endPoint = timeline.TranslatePoint(new Point(targetX, midY), window);
        Assert.NotNull(endPoint);

        window.MouseDown(startPoint!.Value, MouseButton.Left);
        window.MouseMove(endPoint!.Value);
        window.MouseUp(endPoint.Value, MouseButton.Left);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.InRange((vm.DraftFromDate!.Value.Date - originalFrom).Days, 1, 3);
        Assert.Equal(originalTo, vm.DraftToDate);
        Assert.Equal(1, query.DailyCalls);

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Panel_with_timeline_is_not_clipped_by_flyout()
    {
        var daily = Enumerable.Range(0, 20)
            .Select(i => Point(2025, 12, 5 + i, 1_000))
            .ToList();
        var (window, picker, vm, _, _) = CreateHost(daily);

        var flyout = OpenFlyout(picker);
        var timeline = OpenTimeline(flyout);
        await vm.EnsureTimelineLoadedAsync();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var panel = Find<StackPanel>(flyout, "CustomPanel");
        var presenter = panel.GetVisualAncestors().OfType<FlyoutPresenter>().First();
        var topLeft = panel.TranslatePoint(default, presenter);
        Assert.NotNull(topLeft);
        Assert.True(
            panel.DesiredSize.Height + 20 <= 660 + 1,
            $"面板 DesiredSize {panel.DesiredSize.Height:0.#} + 弹层 padding 20 不应超过 MaxHeight 660");
        Assert.True(presenter.Bounds.Height <= 660 + 1, $"弹层高度 {presenter.Bounds.Height:0.#} 不应超过 MaxHeight");
        Assert.True(
            topLeft!.Value.Y + panel.Bounds.Height <= presenter.Bounds.Height + 1.5,
            $"面板底部 {topLeft.Value.Y + panel.Bounds.Height:0.#} 超出弹层 {presenter.Bounds.Height:0.#}");
        Assert.InRange(timeline.Bounds.Height, 64, 80);

        // 底部「应用」按钮必须完整可见（面板无 ScrollViewer，溢出会被弹层裁掉）。
        var applyButton = Find<Button>(flyout, "CustomApplyButton");
        Assert.True(applyButton.IsEffectivelyVisible);
        Assert.True(applyButton.Bounds.Height > 0);
        var applyBottom = applyButton.TranslatePoint(new Point(0, applyButton.Bounds.Height), presenter);
        Assert.NotNull(applyBottom);
        Assert.True(applyBottom!.Value.Y <= presenter.Bounds.Height + 1.5,
            $"「应用」按钮底部 {applyBottom.Value.Y:0.#} 超出弹层 {presenter.Bounds.Height:0.#}");

        window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }
}
