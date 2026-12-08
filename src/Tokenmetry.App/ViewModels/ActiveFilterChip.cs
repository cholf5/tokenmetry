using System.Windows.Input;

namespace Tokenmetry.App.ViewModels;

/// <summary>顶栏全局筛选的可清除维度（芯片与弹层的稳定标识，顺序即顶栏展示顺序）。</summary>
public enum FilterDimension
{
    Agent,
    Model,
    Project,
    Device,
    Host,
}

/// <summary>
/// 顶栏「已启用筛选」芯片的不可变展示对象：维度名用低对比小字、值用 chip 文字色，
/// 点芯片即清除该维度（<see cref="ClearCommand"/>）。由 <see cref="MainWindowViewModel"/>
/// 在筛选变化时整组重建——芯片数量最多五个，重建成本可忽略，换取无状态派生。
/// </summary>
public sealed class ActiveFilterChip
{
    public ActiveFilterChip(
        FilterDimension dimension,
        string dimensionLabel,
        string valueLabel,
        string clearTooltip,
        ICommand clearCommand)
    {
        Dimension = dimension;
        DimensionLabel = dimensionLabel;
        ValueLabel = valueLabel;
        ClearTooltip = clearTooltip;
        ClearCommand = clearCommand;
    }

    /// <summary>维度枚举（测试与命令分派用；不参与展示）。</summary>
    public FilterDimension Dimension { get; }

    /// <summary>本地化的维度名（Agent / 模型 / 项目 / 设备 / 宿主）。</summary>
    public string DimensionLabel { get; }

    /// <summary>当前选中项的展示名（可能很长；视图负责省略号截断）。</summary>
    public string ValueLabel { get; }

    /// <summary>无障碍名与悬停提示：「清除 Agent 筛选：Claude Code」。</summary>
    public string ClearTooltip { get; }

    /// <summary>点击芯片执行的清除动作。</summary>
    public ICommand ClearCommand { get; }
}
