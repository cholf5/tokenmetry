using System;
using Tokenmetry.App.Services;

namespace Tokenmetry.App.ViewModels;

/// <summary>
/// 顶栏时间范围选择器（D-020）VM：FilterStateService 的选择绑定面 + 预设服务的入口。
/// 选择弹层只负责选（预设 → 内置 → 自定义）；预设的增删改全部收进
/// <see cref="TimePresetManagerViewModel"/> 打开的独立管理弹窗，列表不再兼做管理面。
/// 预设服务未注入（测试隔离构造）时管理入口诚实隐藏（IsManageAvailable=false），
/// 选择弹层照常可用。生命周期 = 外壳 VM 单例同生命周期，无需订阅语言/筛选变更。
/// </summary>
public partial class TimeRangePickerViewModel : ViewModelBase
{
    private readonly TimeRangePresetService? _presets;

    public TimeRangePickerViewModel(FilterStateService filters, TimeRangePresetService? presets)
    {
        FilterState = filters ?? throw new ArgumentNullException(nameof(filters));
        _presets = presets;
    }

    /// <summary>全局筛选状态（档位选择 / 自定义日期的绑定面）。</summary>
    public FilterStateService FilterState { get; }

    /// <summary>预设管理可用性：预设服务未注入时诚实隐藏管理入口（选择弹层不受影响）。</summary>
    public bool IsManageAvailable => _presets is not null;

    /// <summary>预设服务（管理弹窗的数据源）；未注入时为 null。仅供控件代码后置打开管理窗。</summary>
    public TimeRangePresetService? PresetService => _presets;
}
