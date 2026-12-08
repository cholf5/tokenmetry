using System;
using System.Collections;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Tokenmetry.App.Localization;
using Tokenmetry.App.Styles;

namespace Tokenmetry.App.Controls;

/// <summary>
/// 下拉弹层的观感行为（2026-12-08 下拉表现优化），经 SharedStyles 的
/// Selector="ComboBox" 全局挂载：
///
/// 1. **稳定宽度**：Semi 的 PopupBorder 只约束「不小于触发框宽度」，弹层实际宽度跟随
///    ItemsPresenter 的期望宽度；而 ComboBox 默认面板是 VirtualizingStackPanel，只测量已实现
///    的行——长列表往下滚时实现集合不断变化，弹层就跟着忽宽忽窄。这里在打开瞬间按条目模板
///    量出最宽内容（有上限、有缓存），把 PopupBorder.Width 钉死，滚动时不再变化。
/// 2. **打开淡入**：180ms 透明度过渡（Motion.NormalMs）。
///
/// 关闭不做淡出：Avalonia 的 Popup 没有公开的关闭前回调，唯一办法是把刚关闭的弹层重新打开
/// 演完再关——独立审计确认这会造成 Tab 焦点被劫持、外部点击焦点被抢、滚动位置回跳、触发框
/// 状态与 DropDownOpened/Closed 事件重复（2026-12-08 审计）。安全优先：关闭即收起，
/// 自建下拉控件（完全控制弹层生命周期）才是关闭淡出的正路。
///
/// 宽度策略：≤ <see cref="MaxMeasuredItems"/> 项逐项测量，遇到 <see cref="MaxPopupWidth"/>
/// 提前停止；结果按 ItemsSource/ItemTemplate/条目数/界面语言缓存——大列表首次打开有界，
/// 之后只读缓存，不随滚动变化。超过上限的长文本由条目模板自己截断（顶栏模板已带 ToolTip）。
/// </summary>
public static class ComboBoxPopupPolish
{
    /// <summary>全局启用（SharedStyles.axaml 的 ComboBox 样式置 True）。</summary>
    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<ComboBox, bool>("IsEnabled", typeof(ComboBoxPopupPolish));

    private static readonly AttachedProperty<Behavior?> BehaviorProperty =
        AvaloniaProperty.RegisterAttached<ComboBox, Behavior?>("Behavior", typeof(ComboBoxPopupPolish));

    /// <summary>测试对账入口：最近一次测宽实际实例化/测量的条目数（缓存命中时不再更新）。
    /// 生产代码不读；headless 测试用它证明重复打开没有重新全量测宽。</summary>
    internal static readonly AttachedProperty<int> LastMeasuredItemCountProperty =
        AvaloniaProperty.RegisterAttached<ComboBox, int>(
            "LastMeasuredItemCount", typeof(ComboBoxPopupPolish));

    internal static int GetLastMeasuredItemCount(ComboBox combo) =>
        combo.GetValue(LastMeasuredItemCountProperty);

    // 纵向滚动条在 ScrollViewer 里占的布局宽（Styles/ScrollBarTheme.axaml：条 10px、滑块 6px）。
    // overlay 只隐藏不脱流，长列表出现滚动条时内容可用宽少 10px——测宽必须把它算进去。
    private const double ScrollBarWidth = 10;
    // 取整/边框余量：避免最宽项因亚像素取整被裁 1–2px。
    private const double WidthSlack = 4;

    // 弹层宽度上限：保证长项目名不会把弹层撑到屏幕外；超出部分由条目模板截断/挂 ToolTip。
    // 触发框本身比上限宽时仍以触发框为准。
    private const double MaxPopupWidth = 520;

    // 单次测量上限：几千项的项目清单不做全量实例化（审计实测 10k 项约 1.2s），
    // 量到上限即停；宽度已按 MaxPopupWidth 封顶，后续更长的条目不会引起弹层变化。
    // 200 项在真实容器（ComboBoxItem + 模板）下仍是一次有界的首开成本；结果会缓存。
    private const int MaxMeasuredItems = 200;

    static ComboBoxPopupPolish()
    {
        IsEnabledProperty.Changed.AddClassHandler<ComboBox>(OnIsEnabledChanged);
    }

    public static bool GetIsEnabled(ComboBox combo) => combo.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(ComboBox combo, bool value) => combo.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(ComboBox combo, AvaloniaPropertyChangedEventArgs e)
    {
        if ((bool)e.NewValue!)
        {
            combo.SetValue(BehaviorProperty, new Behavior(combo));
        }
        else
        {
            combo.GetValue(BehaviorProperty)?.Dispose();
            combo.SetValue(BehaviorProperty, null);
        }
    }

    private sealed class Behavior : IDisposable
    {
        private readonly ComboBox _combo;
        private CancellationTokenSource? _fadeCts;
        private bool _disposed;

        // 宽度缓存：条目源/模板/条目数/界面语言任一变化即失效（语言切换会原位刷新 Label）。
        private IEnumerable? _measuredSource;
        private object? _measuredTemplate;
        private int _measuredCount;
        private AppLanguage _measuredLanguage;
        private double _measuredWidth;

        public Behavior(ComboBox combo)
        {
            _combo = combo;
            _combo.PropertyChanged += OnComboPropertyChanged;
            _combo.DetachedFromVisualTree += OnDetached;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _combo.PropertyChanged -= OnComboPropertyChanged;
            _combo.DetachedFromVisualTree -= OnDetached;
            CancelFade();
        }

        private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e) => CancelFade();

        private void OnComboPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property != ComboBox.IsDropDownOpenProperty)
            {
                return;
            }

            if (!e.GetNewValue<bool>())
            {
                // 关闭即收起（不做关闭淡出，理由见类注释）；打开动画若还没跑完顺势取消。
                CancelFade();
                return;
            }

            var border = FindPopupBorder();
            if (border is null)
            {
                return;
            }

            ApplyStableWidth(border);

            CancelFade();
            var cts = new CancellationTokenSource();
            _fadeCts = cts;
            Motion.RunFadeIn(border, Motion.NormalMs, cancellationToken: cts.Token);
        }

        private void CancelFade()
        {
            if (_fadeCts is null)
            {
                return;
            }

            _fadeCts.Cancel();
            _fadeCts.Dispose();
            _fadeCts = null;
        }

        private Popup? FindPopup()
        {
            // 不缓存实例：模板/主题重套会换 Popup；ComboBox 模板树很小，每次重找代价可忽略。
            return _combo.GetVisualDescendants().OfType<Popup>().FirstOrDefault();
        }

        private Border? FindPopupBorder() => FindPopup()?.Child as Border;

        /// <summary>
        /// 打开瞬间把 PopupBorder.Width 钉住：缓存命中直接复用；未命中则有界测量并写缓存。
        /// 仍以触发框宽度为下限——弹层不会比收起态窄。
        /// </summary>
        private void ApplyStableWidth(Border border)
        {
            var measured = GetOrMeasureWidth();
            if (measured is null)
            {
                return;
            }

            var width = Math.Max(_combo.Bounds.Width, measured.Value);
            if (width > 0)
            {
                border.Width = width;
            }
        }

        private double? GetOrMeasureWidth()
        {
            var source = (IEnumerable?)_combo.ItemsSource ?? _combo.Items;
            var template = _combo.ItemTemplate;
            var count = _combo.ItemCount;
            var language = Translations.Instance.CurrentLanguage;

            if (_measuredWidth > 0
                && ReferenceEquals(_measuredSource, source)
                && ReferenceEquals(_measuredTemplate, template)
                && _measuredCount == count
                && _measuredLanguage == language)
            {
                return _measuredWidth;
            }

            var widest = MeasureWidestItem();
            if (widest is null)
            {
                return null;
            }

            _measuredWidth = Math.Min(
                MaxPopupWidth,
                Math.Ceiling(widest.Value + ScrollBarWidth + WidthSlack));
            _measuredSource = source;
            _measuredTemplate = template;
            _measuredCount = count;
            _measuredLanguage = language;
            return _measuredWidth;
        }

        /// <summary>
        /// 用条目模板测量选项内容宽度（含条目内距）。上限 <see cref="MaxMeasuredItems"/> 项，
        /// 到达 <see cref="MaxPopupWidth"/> 即提前停止；测量宿主挂在 OverlayLayer、Opacity 0、
        /// 当场移除，不参与这一帧的渲染。模板异常/无宿主时放弃钉宽，回退原生行为。
        /// </summary>
        private double? MeasureWidestItem()
        {
            try
            {
                var overlay = OverlayLayer.GetOverlayLayer(_combo);
                if (overlay is null || _combo.ItemCount == 0)
                {
                    _combo.SetValue(LastMeasuredItemCountProperty, -1);
                    return null;
                }

                // Canvas 按无限宽测量子元素（Avalonia Canvas.MeasureOverride 的固定行为）。
                var canvas = new Canvas
                {
                    Opacity = 0,
                    IsHitTestVisible = false,
                    ClipToBounds = true,
                    Width = 1,
                    Height = 1,
                    FlowDirection = _combo.FlowDirection,
                };
                TextElement.SetFontFamily(canvas, _combo.FontFamily);
                TextElement.SetFontSize(canvas, _combo.FontSize);
                TextElement.SetFontStyle(canvas, _combo.FontStyle);
                TextElement.SetFontWeight(canvas, _combo.FontWeight);

                var itemTemplate = _combo.ItemTemplate;
                overlay.Children.Add(canvas);
                try
                {
                    double widest = 0;
                    var measured = 0;
                    var itemTheme = _combo.ItemContainerTheme;
                    foreach (var item in _combo.Items)
                    {
                        // 用真实的 ComboBoxItem 容器测量：条目内距、字体、自定义容器主题全部
                        // 走与弹层同一套解析，不再复制 Semi 的 padding 常量。
                        var container = new ComboBoxItem
                        {
                            Content = item,
                            ContentTemplate = itemTemplate,
                        };
                        if (itemTheme is not null)
                        {
                            container.Theme = itemTheme;
                        }

                        canvas.Children.Add(container);
                        container.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        widest = Math.Max(widest, container.DesiredSize.Width);
                        measured++;

                        if (measured >= MaxMeasuredItems)
                        {
                            break;
                        }

                        // 已经够到上限：再量也不会让最终宽度更大，提前收工。
                        if (Math.Ceiling(widest + ScrollBarWidth + WidthSlack) >= MaxPopupWidth)
                        {
                            break;
                        }
                    }

                    _combo.SetValue(LastMeasuredItemCountProperty, measured);
                    return widest > 0 ? widest : null;
                }
                finally
                {
                    overlay.Children.Remove(canvas);
                }
            }
            catch (Exception)
            {
                // 条目模板异常不能把每次打开都拖垮：放弃钉宽，让 ComboBox 按原生方式开。
                _combo.SetValue(LastMeasuredItemCountProperty, -1);
                return null;
            }
        }
    }
}
