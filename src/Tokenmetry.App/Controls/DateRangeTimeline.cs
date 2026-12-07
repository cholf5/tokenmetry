using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Tokenmetry.App.Controls;

/// <summary>时间轴条形的聚合粒度（跨度 &gt;366 天按周、&gt;730 天按月；否则按日）。</summary>
public enum TimelineGranularity
{
    Day,
    Week,
    Month,
}

/// <summary>
/// 时间轴上的一个条形桶（已按 <see cref="TimelineGranularity"/> 聚合；日期均含端点）。
/// <see cref="Tokens"/> 为桶内 <c>TotalTokens</c> 合计，<see cref="HasData"/> 标记桶内是否有真实 facts。
/// </summary>
public sealed record TimelineBar(DateOnly Start, DateOnly End, long Tokens, bool HasData);

/// <summary>时间轴手柄/键盘改变选区时发出（起止已有序、按天吸附）。</summary>
public sealed class DateRangeTimelineRangeChangedEventArgs(DateTime start, DateTime end) : EventArgs
{
    /// <summary>选区起始日（含）。</summary>
    public DateTime Start { get; } = start;

    /// <summary>选区结束日（含）。</summary>
    public DateTime End { get; } = end;
}

/// <summary>
/// 「自定义范围」面板里的数据密度时间轴（P2）：自绘条形 + 可拖左右手柄的粗选路径。
/// <para>只负责绘制与命中/拖动/键盘换算，不持有查询与筛选：条形、可视域、选区和文案都由 VM/绑定提供。
/// 拖动或键盘只改 <see cref="SelectionStart"/>/<see cref="SelectionEnd"/> 并经
/// <see cref="RangeChanged"/> 通知草稿——绝不在拖动过程中触发查询；「应用」仍由面板按钮原子提交。</para>
/// <para>日期输入框与日历仍是精确路径（WCAG 2.5.7）；本控件额外提供键盘操作：←/→ 移动起始日，
/// Shift+←/→ 移动结束日。</para>
/// </summary>
public class DateRangeTimeline : Control
{
    /// <summary>左右内边距（条形与手柄的绘制区）。与命中换算共用，供测试定位手柄。</summary>
    public const double HorizontalPadding = 10;

    private const double TopTextHeight = 17;
    private const double BottomPadding = 4;
    private const double HandleHitRadius = 8;
    private const double MinBarAreaHeight = 8;

    private static readonly Cursor ResizeCursor = new(StandardCursorType.SizeWestEast);

    private int _dragHandle = -1; // 0 = 起点手柄，1 = 终点手柄
    private DateOnly? _hoverDay;

    /// <summary>条形桶（按时间顺序）。空 = 无数据态。</summary>
    public static readonly StyledProperty<IReadOnlyList<TimelineBar>?> BarsProperty =
        AvaloniaProperty.Register<DateRangeTimeline, IReadOnlyList<TimelineBar>?>(nameof(Bars));

    /// <summary>可视域起始日（含；含草稿端点扩展后的范围）。</summary>
    public static readonly StyledProperty<DateTime?> DomainStartProperty =
        AvaloniaProperty.Register<DateRangeTimeline, DateTime?>(nameof(DomainStart));

    /// <summary>可视域结束日（含）。</summary>
    public static readonly StyledProperty<DateTime?> DomainEndProperty =
        AvaloniaProperty.Register<DateRangeTimeline, DateTime?>(nameof(DomainEnd));

    /// <summary>选区起始日（含；与 VM 草稿同源）。</summary>
    public static readonly StyledProperty<DateTime?> SelectionStartProperty =
        AvaloniaProperty.Register<DateRangeTimeline, DateTime?>(nameof(SelectionStart), defaultBindingMode: Avalonia.Data.BindingMode.OneWay);

    /// <summary>选区结束日（含）。</summary>
    public static readonly StyledProperty<DateTime?> SelectionEndProperty =
        AvaloniaProperty.Register<DateRangeTimeline, DateTime?>(nameof(SelectionEnd), defaultBindingMode: Avalonia.Data.BindingMode.OneWay);

    /// <summary>加载态（保留上一轮条形，顶部显示加载文案）。</summary>
    public static readonly StyledProperty<bool> IsLoadingProperty =
        AvaloniaProperty.Register<DateRangeTimeline, bool>(nameof(IsLoading));

    /// <summary>加载中文案（i18n，经绑定注入）。</summary>
    public static readonly StyledProperty<string?> LoadingTextProperty =
        AvaloniaProperty.Register<DateRangeTimeline, string?>(nameof(LoadingText));

    /// <summary>无数据文案（i18n，经绑定注入）。</summary>
    public static readonly StyledProperty<string?> EmptyTextProperty =
        AvaloniaProperty.Register<DateRangeTimeline, string?>(nameof(EmptyText));

    public static readonly StyledProperty<IBrush?> BarBrushProperty =
        AvaloniaProperty.Register<DateRangeTimeline, IBrush?>(nameof(BarBrush));

    public static readonly StyledProperty<IBrush?> TrackBrushProperty =
        AvaloniaProperty.Register<DateRangeTimeline, IBrush?>(nameof(TrackBrush));

    public static readonly StyledProperty<IBrush?> HandleBrushProperty =
        AvaloniaProperty.Register<DateRangeTimeline, IBrush?>(nameof(HandleBrush));

    public static readonly StyledProperty<IBrush?> SelectionFillBrushProperty =
        AvaloniaProperty.Register<DateRangeTimeline, IBrush?>(nameof(SelectionFillBrush));

    public static readonly StyledProperty<IBrush?> DimBrushProperty =
        AvaloniaProperty.Register<DateRangeTimeline, IBrush?>(nameof(DimBrush));

    public static readonly StyledProperty<IBrush?> TextBrushProperty =
        AvaloniaProperty.Register<DateRangeTimeline, IBrush?>(nameof(TextBrush));

    public static readonly StyledProperty<IBrush?> FocusBrushProperty =
        AvaloniaProperty.Register<DateRangeTimeline, IBrush?>(nameof(FocusBrush));

    public DateRangeTimeline()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    /// <summary>拖动/键盘改变选区（起止有序、按天吸附）。订阅方只改草稿，不触发查询。</summary>
    public event EventHandler<DateRangeTimelineRangeChangedEventArgs>? RangeChanged;

    /// <inheritdoc/>
    public IReadOnlyList<TimelineBar>? Bars
    {
        get => GetValue(BarsProperty);
        set => SetValue(BarsProperty, value);
    }

    /// <inheritdoc/>
    public DateTime? DomainStart
    {
        get => GetValue(DomainStartProperty);
        set => SetValue(DomainStartProperty, value);
    }

    /// <inheritdoc/>
    public DateTime? DomainEnd
    {
        get => GetValue(DomainEndProperty);
        set => SetValue(DomainEndProperty, value);
    }

    /// <inheritdoc/>
    public DateTime? SelectionStart
    {
        get => GetValue(SelectionStartProperty);
        set => SetValue(SelectionStartProperty, value);
    }

    /// <inheritdoc/>
    public DateTime? SelectionEnd
    {
        get => GetValue(SelectionEndProperty);
        set => SetValue(SelectionEndProperty, value);
    }

    /// <inheritdoc/>
    public bool IsLoading
    {
        get => GetValue(IsLoadingProperty);
        set => SetValue(IsLoadingProperty, value);
    }

    /// <inheritdoc/>
    public string? LoadingText
    {
        get => GetValue(LoadingTextProperty);
        set => SetValue(LoadingTextProperty, value);
    }

    /// <inheritdoc/>
    public string? EmptyText
    {
        get => GetValue(EmptyTextProperty);
        set => SetValue(EmptyTextProperty, value);
    }

    /// <inheritdoc/>
    public IBrush? BarBrush
    {
        get => GetValue(BarBrushProperty);
        set => SetValue(BarBrushProperty, value);
    }

    /// <inheritdoc/>
    public IBrush? TrackBrush
    {
        get => GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    /// <inheritdoc/>
    public IBrush? HandleBrush
    {
        get => GetValue(HandleBrushProperty);
        set => SetValue(HandleBrushProperty, value);
    }

    /// <inheritdoc/>
    public IBrush? SelectionFillBrush
    {
        get => GetValue(SelectionFillBrushProperty);
        set => SetValue(SelectionFillBrushProperty, value);
    }

    /// <inheritdoc/>
    public IBrush? DimBrush
    {
        get => GetValue(DimBrushProperty);
        set => SetValue(DimBrushProperty, value);
    }

    /// <inheritdoc/>
    public IBrush? TextBrush
    {
        get => GetValue(TextBrushProperty);
        set => SetValue(TextBrushProperty, value);
    }

    /// <inheritdoc/>
    public IBrush? FocusBrush
    {
        get => GetValue(FocusBrushProperty);
        set => SetValue(FocusBrushProperty, value);
    }

    /// <summary>可视域是否可用（起点/终点齐备且有序）。</summary>
    public bool HasDomain => TryGetDomain(out _, out _);

    /// <summary>当前是否无数据（非加载中且无条形桶）。</summary>
    public bool IsEmpty => !IsLoading && (Bars is null || Bars.Count == 0);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BarsProperty
            || change.Property == DomainStartProperty
            || change.Property == DomainEndProperty
            || change.Property == SelectionStartProperty
            || change.Property == SelectionEndProperty
            || change.Property == IsLoadingProperty
            || change.Property == LoadingTextProperty
            || change.Property == EmptyTextProperty
            || change.Property == BarBrushProperty
            || change.Property == TrackBrushProperty
            || change.Property == HandleBrushProperty
            || change.Property == SelectionFillBrushProperty
            || change.Property == DimBrushProperty
            || change.Property == TextBrushProperty
            || change.Property == FocusBrushProperty)
        {
            InvalidateVisual();
        }
    }

    /// <inheritdoc/>
    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        // 透明底让整个控件参与命中（自绘 Control 未画背景时指针不可靠命中）。
        context.FillRectangle(Brushes.Transparent, bounds);

        var textBrush = TextBrush;
        var hasDomain = TryGetDomain(out var domainStart, out var domainEnd);
        var innerWidth = bounds.Width - (HorizontalPadding * 2);
        var contentTop = TopTextHeight;
        var contentBottom = bounds.Height - BottomPadding;
        var contentHeight = Math.Max(MinBarAreaHeight, contentBottom - contentTop);
        if (contentBottom - contentTop < MinBarAreaHeight)
        {
            contentTop = Math.Max(0, bounds.Height - BottomPadding - MinBarAreaHeight);
        }

        if (!hasDomain || innerWidth <= 4 || contentHeight <= 0)
        {
            var message = IsLoading ? LoadingText : EmptyText;
            DrawCenteredText(context, message, textBrush, bounds);
            DrawFocusRing(context, bounds);
            return;
        }

        var totalDays = domainEnd.DayNumber - domainStart.DayNumber + 1;

        // 轨道：给条形一个稳定的视觉基线。
        var trackRect = new Rect(HorizontalPadding, contentTop, innerWidth, contentHeight);
        if (TrackBrush is { } track)
        {
            using (context.PushOpacity(0.55))
            {
                context.DrawRectangle(track, null, trackRect, 4, 4);
            }
        }

        var hasSelection = TryGetSelection(domainStart, domainEnd, out var selectionStart, out var selectionEnd);
        var startIndex = hasSelection ? Math.Clamp(selectionStart.DayNumber - domainStart.DayNumber, 0, totalDays - 1) : 0;
        var endIndex = hasSelection ? Math.Clamp(selectionEnd.DayNumber - domainStart.DayNumber, startIndex, totalDays - 1) : totalDays - 1;
        var selLeft = XForBoundary(startIndex, domainStart, totalDays, innerWidth);
        var selRight = XForBoundary(endIndex + 1, domainStart, totalDays, innerWidth);

        if (hasSelection && SelectionFillBrush is { } selectionFill)
        {
            using (context.PushOpacity(0.45))
            {
                context.DrawRectangle(
                    selectionFill,
                    null,
                    new Rect(selLeft, contentTop, Math.Max(1, selRight - selLeft), contentHeight),
                    3,
                    3);
            }
        }

        // 条形：按桶内最大 token 归一；有数据但为 0 token 的桶给 2px 矮条（不与空桶混淆）。
        var bars = Bars ?? [];
        var maxTokens = 0L;
        foreach (var bar in bars)
        {
            if (bar.HasData && bar.Tokens > maxTokens)
            {
                maxTokens = bar.Tokens;
            }
        }

        if (BarBrush is { } barBrush)
        {
            foreach (var bar in bars)
            {
                if (!bar.HasData)
                {
                    continue;
                }

                var x1 = XForBoundary(bar.Start.DayNumber - domainStart.DayNumber, domainStart, totalDays, innerWidth);
                var x2 = XForBoundary(bar.End.DayNumber - domainStart.DayNumber + 1, domainStart, totalDays, innerWidth);
                var width = Math.Max(1, x2 - x1 - 1);
                var height = maxTokens > 0 ? contentHeight * bar.Tokens / maxTokens : 0;
                if (height < 2)
                {
                    height = 2;
                }

                context.DrawRectangle(
                    barBrush,
                    null,
                    new Rect(x1, contentBottom - height, width, height),
                    2,
                    2);
            }
        }

        // 区间外压暗：把注意力收在选区，同时保留全局密度形状。
        if (hasSelection && DimBrush is { } dim)
        {
            using (context.PushOpacity(0.55))
            {
                if (selLeft > HorizontalPadding)
                {
                    context.FillRectangle(
                        dim,
                        new Rect(HorizontalPadding, contentTop, selLeft - HorizontalPadding, contentHeight));
                }

                if (selRight < HorizontalPadding + innerWidth)
                {
                    context.FillRectangle(
                        dim,
                        new Rect(selRight, contentTop, HorizontalPadding + innerWidth - selRight, contentHeight));
                }
            }
        }

        // 手柄：起点/终点边界各一根竖条 + 顶部圆点（更易抓握）。
        if (hasSelection && HandleBrush is { } handle)
        {
            DrawHandle(context, handle, selLeft, contentTop, contentHeight);
            DrawHandle(context, handle, selRight, contentTop, contentHeight);
        }

        if (textBrush is not null)
        {
            if (IsLoading)
            {
                DrawText(context, LoadingText, textBrush, new Point(HorizontalPadding, 1), innerWidth);
            }
            else if (_hoverDay is { } hover && hover >= domainStart && hover <= domainEnd)
            {
                var hoverText = FormatHoverText(hover);
                DrawText(context, hoverText, textBrush, new Point(HorizontalPadding, 1), innerWidth);

                var hoverX = XForBoundary(hover.DayNumber - domainStart.DayNumber, domainStart, totalDays, innerWidth);
                using (context.PushOpacity(0.25))
                {
                    context.FillRectangle(textBrush, new Rect(hoverX, contentTop, 1, contentHeight));
                }
            }
        }

        DrawFocusRing(context, bounds);
    }

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();

        if (!TryGetDomain(out var domainStart, out var domainEnd)
            || !TryGetSelection(domainStart, domainEnd, out _, out _))
        {
            return;
        }

        var totalDays = domainEnd.DayNumber - domainStart.DayNumber + 1;
        var innerWidth = Bounds.Width - (HorizontalPadding * 2);
        if (innerWidth <= 0)
        {
            return;
        }

        var (leftX, rightX) = HandlePositions(domainStart, domainEnd, totalDays, innerWidth);
        var x = e.GetPosition(this).X;
        var toLeft = Math.Abs(x - leftX);
        var toRight = Math.Abs(x - rightX);
        if (Math.Min(toLeft, toRight) > HandleHitRadius)
        {
            // 仅手柄附近起拖；命中半径外按普通聚焦点击处理。
            return;
        }

        _dragHandle = toLeft <= toRight ? 0 : 1;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (!TryGetDomain(out var domainStart, out var domainEnd))
        {
            return;
        }

        var totalDays = domainEnd.DayNumber - domainStart.DayNumber + 1;
        var innerWidth = Bounds.Width - (HorizontalPadding * 2);
        if (innerWidth <= 0)
        {
            return;
        }

        var position = e.GetPosition(this);
        if (_dragHandle >= 0 && e.Pointer.Captured == this)
        {
            MoveHandle(position.X, domainStart, domainEnd, totalDays, innerWidth);
            e.Handled = true;
            return;
        }

        var day = DayAtX(position.X, domainStart, totalDays, innerWidth);
        if (_hoverDay != day)
        {
            _hoverDay = day;
            InvalidateVisual();
        }

        var (leftX, rightX) = HandlePositions(domainStart, domainEnd, totalDays, innerWidth);
        var nearHandle = Math.Abs(position.X - leftX) <= HandleHitRadius
            || Math.Abs(position.X - rightX) <= HandleHitRadius;
        Cursor = nearHandle ? ResizeCursor : null;
    }

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragHandle >= 0)
        {
            _dragHandle = -1;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    /// <summary>捕获被系统/其他控件抢走（窗口失焦、弹层收起等）：清掉拖动态与鼠标指针，避免下一次移动误拖。</summary>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        Cursor = null;
        if (_dragHandle >= 0)
        {
            _dragHandle = -1;
            InvalidateVisual();
        }
    }

    /// <summary>焦点环是自绘的：焦点进出必须显式重绘（否则点入后环要等下一次无关重绘才出现）。</summary>
    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hoverDay is not null)
        {
            _hoverDay = null;
            InvalidateVisual();
        }

        if (_dragHandle < 0)
        {
            Cursor = null;
        }
    }

    /// <inheritdoc/>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (!TryGetDomain(out var domainStart, out var domainEnd))
        {
            return;
        }

        var delta = e.Key switch
        {
            Key.Left => -1,
            Key.Right => 1,
            _ => 0,
        };
        if (delta == 0)
        {
            return;
        }

        var totalDays = domainEnd.DayNumber - domainStart.DayNumber + 1;
        var hasSelection = TryGetSelection(domainStart, domainEnd, out var selectionStart, out var selectionEnd);
        var startIndex = hasSelection ? Math.Clamp(selectionStart.DayNumber - domainStart.DayNumber, 0, totalDays - 1) : 0;
        var endIndex = hasSelection ? Math.Clamp(selectionEnd.DayNumber - domainStart.DayNumber, startIndex, totalDays - 1) : totalDays - 1;

        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            endIndex = Math.Clamp(endIndex + delta, startIndex, totalDays - 1);
        }
        else
        {
            startIndex = Math.Clamp(startIndex + delta, 0, endIndex);
        }

        ApplySelection(startIndex, endIndex, domainStart);
        e.Handled = true;
    }

    private void MoveHandle(double x, DateOnly domainStart, DateOnly domainEnd, int totalDays, double innerWidth)
    {
        var hasSelection = TryGetSelection(domainStart, domainEnd, out var selectionStart, out var selectionEnd);
        if (!hasSelection)
        {
            return;
        }

        var startIndex = Math.Clamp(selectionStart.DayNumber - domainStart.DayNumber, 0, totalDays - 1);
        var endIndex = Math.Clamp(selectionEnd.DayNumber - domainStart.DayNumber, startIndex, totalDays - 1);

        if (_dragHandle == 0)
        {
            var index = Math.Clamp(DayIndexAtX(x, totalDays, innerWidth), 0, endIndex);
            startIndex = index;
        }
        else
        {
            var index = Math.Clamp(DayIndexAtBoundary(x, totalDays, innerWidth), startIndex, totalDays - 1);
            endIndex = index;
        }

        ApplySelection(startIndex, endIndex, domainStart);
    }

    private void ApplySelection(int startIndex, int endIndex, DateOnly domainStart)
    {
        var start = domainStart.AddDays(startIndex).ToDateTime(TimeOnly.MinValue);
        var end = domainStart.AddDays(endIndex).ToDateTime(TimeOnly.MinValue);
        SetCurrentValue(SelectionStartProperty, (DateTime?)start);
        SetCurrentValue(SelectionEndProperty, (DateTime?)end);
        RangeChanged?.Invoke(this, new DateRangeTimelineRangeChangedEventArgs(start, end));
    }

    private bool TryGetSelection(DateOnly domainStart, DateOnly domainEnd, out DateOnly start, out DateOnly end)
    {
        var from = SelectionStart is { } f ? DateOnly.FromDateTime(f) : (DateOnly?)null;
        var to = SelectionEnd is { } t ? DateOnly.FromDateTime(t) : (DateOnly?)null;
        start = from ?? domainStart;
        end = to ?? domainEnd;
        if (start > end)
        {
            (start, end) = (end, start);
        }

        return from is not null || to is not null;
    }

    private bool TryGetDomain(out DateOnly start, out DateOnly end)
    {
        start = default;
        end = default;
        if (DomainStart is not { } from || DomainEnd is not { } to)
        {
            return false;
        }

        if (from.Date > to.Date)
        {
            return false;
        }

        start = DateOnly.FromDateTime(from);
        end = DateOnly.FromDateTime(to);
        return true;
    }

    private (double Left, double Right) HandlePositions(
        DateOnly domainStart, DateOnly domainEnd, int totalDays, double innerWidth)
    {
        if (!TryGetSelection(domainStart, domainEnd, out var start, out var end))
        {
            return (HorizontalPadding, HorizontalPadding + innerWidth);
        }

        var startIndex = Math.Clamp(start.DayNumber - domainStart.DayNumber, 0, totalDays - 1);
        var endIndex = Math.Clamp(end.DayNumber - domainStart.DayNumber, startIndex, totalDays - 1);
        return (
            XForBoundary(startIndex, domainStart, totalDays, innerWidth),
            XForBoundary(endIndex + 1, domainStart, totalDays, innerWidth));
    }

    private DateOnly DayAtX(double x, DateOnly domainStart, int totalDays, double innerWidth)
    {
        var index = DayIndexAtX(x, totalDays, innerWidth);
        return domainStart.AddDays(index);
    }

    internal static int DayIndexAtX(double x, int totalDays, double innerWidth) =>
        Math.Clamp((int)Math.Floor((x - HorizontalPadding) / innerWidth * totalDays), 0, totalDays - 1);

    internal static int DayIndexAtBoundary(double x, int totalDays, double innerWidth) =>
        Math.Clamp((int)Math.Ceiling((x - HorizontalPadding) / innerWidth * totalDays) - 1, 0, totalDays - 1);

    internal static double XForBoundary(int boundaryIndex, DateOnly domainStart, int totalDays, double innerWidth) =>
        HorizontalPadding + (innerWidth * boundaryIndex / totalDays);

    private string? FormatHoverText(DateOnly day)
    {
        var tokens = 0L;
        var bucketStart = day;
        var bucketEnd = day;
        if (Bars is { } bars)
        {
            foreach (var bar in bars)
            {
                if (day < bar.Start || day > bar.End)
                {
                    continue;
                }

                tokens = bar.Tokens;
                bucketStart = bar.Start;
                bucketEnd = bar.End;
                break;
            }
        }

        var dateText = bucketStart == bucketEnd
            ? bucketStart.ToString("d", CultureInfo.CurrentCulture)
            : $"{bucketStart.ToString("d", CultureInfo.CurrentCulture)} – {bucketEnd.ToString("d", CultureInfo.CurrentCulture)}";
        var tokenText = TrendChart.FormatCompactTokens(tokens);
        var unit = Localization.Translations.Instance.ChartTipTokenUnit;
        return $"{dateText} · {tokenText} {unit}";
    }

    private void DrawHandle(DrawingContext context, IBrush brush, double x, double top, double height)
    {
        context.DrawRectangle(brush, null, new Rect(x - 2, top - 2, 4, height + 4), 2, 2);
        context.DrawEllipse(brush, null, new Point(x, top + 4), 3, 3);
    }

    private void DrawFocusRing(DrawingContext context, Rect bounds)
    {
        if (!IsFocused || FocusBrush is not { } focus)
        {
            return;
        }

        context.DrawRectangle(
            null,
            new Pen(focus, 1),
            new Rect(0.5, 0.5, Math.Max(0, bounds.Width - 1), Math.Max(0, bounds.Height - 1)),
            5,
            5);
    }

    private void DrawText(DrawingContext context, string? text, IBrush? brush, Point origin, double maxWidth)
    {
        if (string.IsNullOrEmpty(text) || brush is null)
        {
            return;
        }

        using (context.PushClip(new Rect(origin.X, 0, Math.Max(1, maxWidth), Bounds.Height)))
        {
            context.DrawText(CreateFormattedText(text, brush), origin);
        }
    }

    private void DrawCenteredText(DrawingContext context, string? text, IBrush? brush, Rect bounds)
    {
        if (string.IsNullOrEmpty(text) || brush is null)
        {
            return;
        }

        var formatted = CreateFormattedText(text, brush);
        var origin = new Point(
            Math.Max(0, (bounds.Width - formatted.Width) / 2),
            Math.Max(0, (bounds.Height - formatted.Height) / 2));
        context.DrawText(formatted, origin);
    }

    private FormattedText CreateFormattedText(string text, IBrush brush) =>
        new(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default),
            12,
            brush);
}
