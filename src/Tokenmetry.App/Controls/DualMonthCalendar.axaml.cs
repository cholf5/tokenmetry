using System;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Tokenmetry.App.Localization;

namespace Tokenmetry.App.Controls;

/// <summary>双月范围日历改变选区时发出（起止已有序、按天吸附）。</summary>
public sealed class DualMonthCalendarRangeChangedEventArgs(DateTime start, DateTime end) : EventArgs
{
    /// <summary>选区起始日（含）。</summary>
    public DateTime Start { get; } = start;

    /// <summary>选区结束日（含）。</summary>
    public DateTime End { get; } = end;
}

/// <summary>
/// 自定义范围面板里的双月范围日历（P3）：并排两个月，跨月区间两次点击成段。
/// <para>为什么不用两个原生 <see cref="Calendar"/> 并排：原生控件各自维护独立的点击状态
/// （第一次点起点、第二次点终点）与独立的月份头/翻月箭头，跨控件「起点在左、终点在右」无法
/// 在不侵入内部状态的前提下稳定成段，第三击重置也会因两个控件各自的 pending 状态而漂移；
/// 这里用真实 <see cref="Button"/> 网格，把两次点击语义收在一个控件里（锚点 → 补终点 → 再点重置）。</para>
/// <para>选择只发出 <see cref="RangeSelectionChanged"/>，由宿主写入 VM 草稿；本控件不查库、不切档。
/// 外部草稿变化（输入框/时间轴/快捷跨度）经 <see cref="SyncFromDraft"/> 同步：清掉未完成的
/// 点击锚点，并在草稿端点滑出可视双月时把视图定位到端点所在月。</para>
/// <para>键盘：日期是真实可聚焦按钮，方向键移动焦点（跨出可视双月时整体翻一月）、
/// Enter/空格选起止、PageUp/PageDown 整体翻两个月。左右翻月箭头平移一个月（保留一个重叠月，
/// 滑动式浏览）。容器 <c>TabNavigation=Once</c> 让整个日历只占一个 Tab 停靠位，不形成键盘陷阱；
/// 左右翻月按钮 <c>Focusable=false</c>，键盘路径由 PageUp/PageDown 承担。</para>
/// <para>F7（中缝是有意留断的，不要补连接带）：两个月份是各自独立的 6 周栅格，行并不对齐——
/// 左月最后一天与右月 1 号常落在不同的周行（例如 2026-11 的 30 日在下半部，而 2026-12 的 1 日
/// 在第一行）。12 DIP 中缝因此不是一条可以横跨两月的水平带：补一条连接带会把「不同周的格子」
/// 谎报成左右相邻。选段在每个面板内各自完整呈现（起点 / 中段 / 终点都按各自月历绘制），中缝
/// 只表达月份边界。</para>
/// </summary>
public partial class DualMonthCalendar : UserControl
{
    private const int Weeks = 6;
    private const int DaysPerWeek = 7;
    private const int CellCount = Weeks * DaysPerWeek;

    /// <summary>双月视图最晚能停靠的左月。上界止于 9999-11：右月必须恒为 9999-12，
    /// 若允许停在 9999-12 两个面板会显示同一个月（N5）。</summary>
    private static readonly DateTime MaxDisplayMonth = new(9999, 11, 1);

    /// <summary>双月视图最早能停靠的左月（右月为 0001-02）。</summary>
    private static readonly DateTime MinDisplayMonth = new(1, 1, 1);

    private readonly Button[] _leftDays = new Button[CellCount];
    private readonly Button[] _rightDays = new Button[CellCount];
    private readonly TextBlock[] _leftWeekdays = new TextBlock[DaysPerWeek];
    private readonly TextBlock[] _rightWeekdays = new TextBlock[DaysPerWeek];

    private DateTime _displayMonth;
    private DateTime? _anchor;
    private bool _cellsReady;
    private bool _translationsSubscribed;

    /// <summary>选区起始日（含；与 VM 草稿同源，OneWay 绑定）。</summary>
    public static readonly StyledProperty<DateTime?> SelectionStartProperty =
        AvaloniaProperty.Register<DualMonthCalendar, DateTime?>(
            nameof(SelectionStart), defaultBindingMode: BindingMode.OneWay);

    /// <summary>选区结束日（含）。</summary>
    public static readonly StyledProperty<DateTime?> SelectionEndProperty =
        AvaloniaProperty.Register<DualMonthCalendar, DateTime?>(
            nameof(SelectionEnd), defaultBindingMode: BindingMode.OneWay);

    public DualMonthCalendar()
    {
        InitializeComponent();

        _displayMonth = ClampDisplayMonth(FirstOfMonth(DateTime.Today));
        BuildMonthPanel(LeftMonthPanel, _leftDays, _leftWeekdays);
        BuildMonthPanel(RightMonthPanel, _rightDays, _rightWeekdays);
        _cellsReady = true;
        UpdateCells();

        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
    }

    /// <summary>左侧月份（该月 1 日）；右侧月份恒为其后一个月。</summary>
    public DateTime DisplayMonth => _displayMonth;

    /// <summary>用户点击完成一次起止选择后发出（两次点击才成完整区间；第三击重新起锚）。</summary>
    public event EventHandler<DualMonthCalendarRangeChangedEventArgs>? RangeSelectionChanged;

    /// <summary>选区起始日（含）。</summary>
    public DateTime? SelectionStart
    {
        get => GetValue(SelectionStartProperty);
        set => SetValue(SelectionStartProperty, value);
    }

    /// <summary>选区结束日（含）。</summary>
    public DateTime? SelectionEnd
    {
        get => GetValue(SelectionEndProperty);
        set => SetValue(SelectionEndProperty, value);
    }

    /// <summary>
    /// 外部草稿变化（输入框 / 时间轴 / 快捷跨度）：清掉未完成的点击锚点（把当前草稿视为
    /// 已完整的区间），选区高亮随之刷新；草稿端点不在可视双月内时把视图定位到起点所在月。
    /// </summary>
    public void SyncFromDraft()
    {
        _anchor = null;

        var anchorDate = (SelectionStart ?? SelectionEnd)?.Date;
        if (anchorDate is { } date && !IsDateVisible(date))
        {
            // 换月需要重排格子（SetDisplayMonth 内部走全量 UpdateCells）。
            SetDisplayMonth(FirstOfMonth(date));
        }
        else
        {
            UpdateSelection();
        }
    }

    /// <summary>
    /// 收起/取消/Esc 后复位视图：清掉未完成的点击锚点，并把双月带回当前月，避免下次打开
    /// 沿用旧锚点（第一击误与上次遗留起点成段）或显示上次浏览到的月份残影。
    /// </summary>
    public void ResetView()
    {
        _anchor = null;
        var current = ClampDisplayMonth(FirstOfMonth(DateTime.Today));
        if (_displayMonth != current)
        {
            _displayMonth = current;
            UpdateCells();
        }
        else
        {
            UpdateSelection();
        }
    }

    /// <inheritdoc/>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SelectionStartProperty || change.Property == SelectionEndProperty)
        {
            // 只更新可见两月的选中类（O(84)），不重写内容/无障碍名；时间轴按天拖动时这条路径
            // 每个移动都会走，不能与「换月重排」同级开销。
            UpdateSelection();
        }
    }

    private void BuildMonthPanel(StackPanel panel, Button[] days, TextBlock[] weekdays)
    {
        var weekdayRow = new UniformGrid { Columns = DaysPerWeek, Rows = 1 };
        for (var i = 0; i < DaysPerWeek; i++)
        {
            var label = new TextBlock
            {
                Classes = { "cal-weekday" },
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };
            weekdays[i] = label;
            weekdayRow.Children.Add(label);
        }

        var dayGrid = new UniformGrid { Columns = DaysPerWeek, Rows = Weeks };
        for (var i = 0; i < CellCount; i++)
        {
            var button = new Button
            {
                Classes = { "cal-day" },
                Padding = new Thickness(0),
                MinWidth = 30,
                MinHeight = 26,
                FontSize = 12,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };
            button.Click += OnDayClick;
            button.KeyDown += OnDayKeyDown;
            days[i] = button;
            dayGrid.Children.Add(button);
        }

        panel.Children.Add(weekdayRow);
        panel.Children.Add(dayGrid);
    }

    /// <summary>重排两个月的格子（月份变化 / 语言或文化变化都走这里）。选区类由
    /// <see cref="UpdateSelection"/> 单独维护；这里只在重建 Tag/内容时顺手刷新一次。</summary>
    private void UpdateCells()
    {
        var rightMonth = AddMonthsExact(_displayMonth, 1);
        UpdateWeekdayLabels(_leftWeekdays);
        UpdateWeekdayLabels(_rightWeekdays);
        UpdateMonthCells(_leftDays, _displayMonth);
        UpdateMonthCells(_rightDays, rightMonth);

        LeftHeader.Text = FormatMonth(_displayMonth);
        RightHeader.Text = FormatMonth(rightMonth);

        // N5：边界处箭头置灰（ShiftMonths 同时夹紧，真实点击/PageUp/PageDown 都空转不抛）。
        // 上界左月恒为 9999-11、右月恒为 9999-12，不再出现左右两个 9999-12；
        // 下界左月为 0001-01、右月为 0001-02。
        PreviousMonthsButton.IsEnabled = _displayMonth > MinDisplayMonth;
        NextMonthsButton.IsEnabled = _displayMonth < MaxDisplayMonth;

        AutomationProperties.SetName(
            PreviousMonthsButton, Translations.Instance.TimeRangeCalendarPreviousMonths);
        AutomationProperties.SetName(
            NextMonthsButton, Translations.Instance.TimeRangeCalendarNextMonths);
    }

    private static void UpdateWeekdayLabels(TextBlock[] labels)
    {
        var names = CultureInfo.CurrentCulture.DateTimeFormat.AbbreviatedDayNames;
        for (var i = 0; i < DaysPerWeek; i++)
        {
            // 周一起始：Monday=1..Sunday=0。
            var dayIndex = ((int)DayOfWeek.Monday + i) % DaysPerWeek;
            labels[i].Text = names[dayIndex];
        }
    }

    private void UpdateMonthCells(Button[] days, DateTime month)
    {
        var first = FirstOfMonth(month);
        var leading = ((int)first.DayOfWeek + 6) % DaysPerWeek;
        var daysInMonth = DateTime.DaysInMonth(first.Year, first.Month);
        var (rangeStart, rangeEnd) = OrderedSelection();
        var today = DateTime.Today;

        for (var index = 0; index < CellCount; index++)
        {
            var button = days[index];
            var dayNumber = index - leading + 1;
            if (dayNumber < 1 || dayNumber > daysInMonth)
            {
                button.Tag = null;
                button.Content = string.Empty;
                button.Focusable = false;
                button.IsHitTestVisible = false;
                button.IsEnabled = false; // 空白格不进无障碍树/不动键盘序列
                ClearDayClasses(button);
                button.Classes.Set("blank", true);
                AutomationProperties.SetName(button, string.Empty);
                continue;
            }

            var date = first.AddDays(dayNumber - 1);
            button.Tag = date;
            button.Content = dayNumber.ToString(CultureInfo.CurrentCulture);
            button.Focusable = true;
            button.IsHitTestVisible = true;
            button.IsEnabled = true;
            button.Classes.Set("blank", false);
            AutomationProperties.SetName(button, date.ToString("D", CultureInfo.CurrentCulture));
            ApplySelectionClasses(button, date, rangeStart, rangeEnd, today);
        }
    }

    /// <summary>只更新可见两月的选中/今天类（不重建内容、不重写无障碍名）。
    /// 时间轴按天拖动时每次草稿变化都走这里，代价固定为 84 个格子的类切换，与区间跨度无关。</summary>
    private void UpdateSelection()
    {
        if (!_cellsReady)
        {
            return;
        }

        var (rangeStart, rangeEnd) = OrderedSelection();
        var today = DateTime.Today;
        UpdateSelectionForMonth(_leftDays, rangeStart, rangeEnd, today);
        UpdateSelectionForMonth(_rightDays, rangeStart, rangeEnd, today);
    }

    private static void UpdateSelectionForMonth(
        Button[] days, DateTime? rangeStart, DateTime? rangeEnd, DateTime today)
    {
        foreach (var button in days)
        {
            if (button.Tag is DateTime date)
            {
                ApplySelectionClasses(button, date, rangeStart, rangeEnd, today);
            }
        }
    }

    private static void ApplySelectionClasses(
        Button button, DateTime date, DateTime? rangeStart, DateTime? rangeEnd, DateTime today)
    {
        var isStart = rangeStart is { } start && date == start;
        var isEnd = rangeEnd is { } end && date == end;
        var sameDay = rangeStart is { } startDay && rangeEnd is { } endDay && startDay == endDay;
        var isMiddle = rangeStart is { } middleStart && rangeEnd is { } middleEnd
            && middleStart < middleEnd && date > middleStart && date < middleEnd;
        var single = (isStart && rangeEnd is null)
            || (isEnd && rangeStart is null)
            || (sameDay && isStart);

        button.Classes.Set("range-single", single);
        button.Classes.Set("range-start", !single && isStart);
        button.Classes.Set("range-end", !single && isEnd);
        button.Classes.Set("range-middle", isMiddle);
        button.Classes.Set("today", date == today);
    }

    private static void ClearDayClasses(Button button)
    {
        button.Classes.Set("range-middle", false);
        button.Classes.Set("range-start", false);
        button.Classes.Set("range-end", false);
        button.Classes.Set("range-single", false);
        button.Classes.Set("today", false);
    }

    private (DateTime? Start, DateTime? End) OrderedSelection()
    {
        var start = SelectionStart?.Date;
        var end = SelectionEnd?.Date;
        if (start is { } s && end is { } e && s > e)
        {
            return (e, s);
        }

        return (start, end);
    }

    private void OnDayClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DateTime date })
        {
            SelectDate(date);
        }
    }

    /// <summary>两次点击语义：无锚点 → 立起锚点（单日）；有锚点 → 补齐有序区间并清锚点。
    /// 完成后的下一击重新立锚点（第三击重置）。</summary>
    private void SelectDate(DateTime date)
    {
        date = date.Date;
        DateTime start;
        DateTime end;
        if (_anchor is { } anchor)
        {
            start = anchor <= date ? anchor : date;
            end = anchor <= date ? date : anchor;
            _anchor = null;
        }
        else
        {
            _anchor = date;
            start = end = date;
        }

        SetCurrentValue(SelectionStartProperty, (DateTime?)start);
        SetCurrentValue(SelectionEndProperty, (DateTime?)end);
        UpdateSelection();
        RangeSelectionChanged?.Invoke(this, new DualMonthCalendarRangeChangedEventArgs(start, end));
    }

    private void ShiftMonths(int delta)
    {
        _displayMonth = ClampDisplayMonth(AddMonthsExact(_displayMonth, delta));
        UpdateCells();
    }

    private void SetDisplayMonth(DateTime month)
    {
        var first = ClampDisplayMonth(month);
        if (first == _displayMonth)
        {
            return;
        }

        _displayMonth = first;
        UpdateCells();
    }

    private bool IsDateVisible(DateTime date) =>
        date.Date >= FirstOfMonth(_displayMonth)
        && date.Date <= LastOfMonth(AddMonthsExact(_displayMonth, 1));

    private void FocusDate(DateTime target)
    {
        target = target.Date;
        if (!IsDateVisible(target))
        {
            if (target < FirstOfMonth(_displayMonth))
            {
                SetDisplayMonth(FirstOfMonth(target));
            }
            else
            {
                // 统一走 AddMonthsExact：DateTime.AddMonths 在 0001-01 上会抛越界，
                // 且未来若上界变化也不会在这里漂移。
                SetDisplayMonth(AddMonthsExact(FirstOfMonth(target), -1));
            }
        }

        FindDayButton(target)?.Focus();
    }

    private Button? FindDayButton(DateTime date)
    {
        foreach (var button in _leftDays)
        {
            if (button.Tag is DateTime tagged && tagged.Date == date)
            {
                return button;
            }
        }

        foreach (var button in _rightDays)
        {
            if (button.Tag is DateTime tagged && tagged.Date == date)
            {
                return button;
            }
        }

        return null;
    }

    /// <summary>Tab 进入 Once 日历组时容器先拿到焦点：立即转给选区/今天的日期格子，
    /// 让键盘用户落在真实可操作的日期上，而不是一个无操作的容器（下一次 Tab 仍离开日历组）。</summary>
    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (ReferenceEquals(e.Source, this))
        {
            FocusInitialDay();
        }
    }

    private void FocusInitialDay()
    {
        var target = SelectionStart?.Date ?? SelectionEnd?.Date ?? DateTime.Today;
        if (!IsDateVisible(target))
        {
            target = FirstOfMonth(_displayMonth);
        }

        FindDayButton(target)?.Focus();
    }

    private void OnDayKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not Button { Tag: DateTime date })
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Left:
                FocusDate(AddDaysClamped(date, -1));
                e.Handled = true;
                break;
            case Key.Right:
                FocusDate(AddDaysClamped(date, 1));
                e.Handled = true;
                break;
            case Key.Up:
                FocusDate(AddDaysClamped(date, -DaysPerWeek));
                e.Handled = true;
                break;
            case Key.Down:
                FocusDate(AddDaysClamped(date, DaysPerWeek));
                e.Handled = true;
                break;
            case Key.PageUp:
                ShiftMonths(-2);
                FocusDate(AddMonthsClamped(date, -2));
                e.Handled = true;
                break;
            case Key.PageDown:
                ShiftMonths(2);
                FocusDate(AddMonthsClamped(date, 2));
                e.Handled = true;
                break;
        }
    }

    /// <summary>箭头翻月步长：滑动一个月并保留一个重叠月（PageUp/PageDown 才翻两个月）。</summary>
    private void OnPreviousMonthsClick(object? sender, RoutedEventArgs e) => ShiftMonths(-1);

    private void OnNextMonthsClick(object? sender, RoutedEventArgs e) => ShiftMonths(1);

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (!_translationsSubscribed)
        {
            Translations.Instance.PropertyChanged += OnTranslationsChanged;
            _translationsSubscribed = true;
        }

        // 弹层关闭期间切语言时控件不在树上（订阅已随 Detach 解除）；重新挂载时补一次重译，
        // 避免翻月按钮的无障碍名沿用打开前的旧语言。
        UpdateCells();
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_translationsSubscribed)
        {
            Translations.Instance.PropertyChanged -= OnTranslationsChanged;
            _translationsSubscribed = false;
        }
    }

    private void OnTranslationsChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 切换语言会一次性广播全部属性；这里的命令式文案（翻月按钮无障碍名）随之重译。
        if (e.PropertyName is nameof(Translations.CurrentLanguage) or null)
        {
            UpdateCells();
        }
    }

    private static DateTime FirstOfMonth(DateTime date) => new(date.Year, date.Month, 1);

    /// <summary>把左月游标夹到可显示范围（0001-01 … 9999-11），保证右月永远存在
    /// （9999-11 的右月是 9999-12，不会与左月重合）。</summary>
    private static DateTime ClampDisplayMonth(DateTime month)
    {
        var first = FirstOfMonth(month);
        if (first < MinDisplayMonth)
        {
            return MinDisplayMonth;
        }

        return first > MaxDisplayMonth ? MaxDisplayMonth : first;
    }

    /// <summary>
    /// 以「年 × 12 + 月」推进月份游标，再重建当月 1 日；对 31 日/闰年无漂移
    /// （不从「某月 31 日」反复 AddMonths）。
    /// </summary>
    private static DateTime AddMonthsExact(DateTime firstOfMonth, int delta)
    {
        var monthIndex = Math.Clamp(
            (firstOfMonth.Year * 12) + (firstOfMonth.Month - 1) + delta,
            12,
            (9999 * 12) + 11);
        return new DateTime(monthIndex / 12, (monthIndex % 12) + 1, 1);
    }

    /// <summary>按天移动并夹到 DateTime 边界（0001-01-01 / 9999-12-31），不抛越界异常。</summary>
    private static DateTime AddDaysClamped(DateTime date, int days)
    {
        var ticks = date.Ticks + ((long)days * TimeSpan.TicksPerDay);
        if (ticks > DateTime.MaxValue.Ticks)
        {
            return DateTime.MaxValue.Date;
        }

        if (ticks < DateTime.MinValue.Ticks)
        {
            return DateTime.MinValue.Date;
        }

        return new DateTime(ticks).Date;
    }

    /// <summary>按月份移动并夹到 1..9999 年；日号按目标月收口（31 日不漂移）。</summary>
    private static DateTime AddMonthsClamped(DateTime date, int months)
    {
        var monthIndex = (date.Year * 12) + (date.Month - 1) + months;
        if (monthIndex < 12)
        {
            return DateTime.MinValue.Date;
        }

        if (monthIndex > (9999 * 12) + 11)
        {
            return DateTime.MaxValue.Date;
        }

        var year = monthIndex / 12;
        var month = (monthIndex % 12) + 1;
        var day = Math.Min(date.Day, DateTime.DaysInMonth(year, month));
        return new DateTime(year, month, day);
    }

    private static DateTime LastOfMonth(DateTime date) =>
        new(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month));

    private static string FormatMonth(DateTime month) => month.ToString("Y", CultureInfo.CurrentCulture);
}
