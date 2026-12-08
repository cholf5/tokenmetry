using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tokenmetry.App.DependencyInjection;
using Tokenmetry.App.Services;
using Tokenmetry.App.ViewModels;
using Tokenmetry.App.Views;
using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Services;
using Xunit;

namespace Tokenmetry.App.Headless.Tests.Shell;

/// <summary>
/// 顶栏筛选收拢（2026-12-08）的 headless 契约：五个维度不再常驻顶栏，而是进筛选弹层；
/// 非默认维度以可清除芯片常驻显示；「重置全部」五维原子回落；状态摘要就绪态只留时刻、
/// 异常态保留完整状态词。
/// </summary>
public class TopBarFilterChipsTests
{
    private static MainWindowViewModel CreateShell(FilterStateService filters) =>
        new(filters,
            AppServices.Get<SettingsViewModel>(),
            AppServices.Get<DataPricingViewModel>(),
            AppServices.Get<IUsageQueryService>(),
            AppServices.Get<AgentCatalogService>(),
            AppServices.Get<IToastService>(),
            AppServices.Get<PricingEngine>());

    [AvaloniaFact]
    public async Task Active_filters_render_removable_chips_and_reset_all_clears_every_dimension()
    {
        // 外壳 VM 构造时会 fire-and-forget 拉取真实筛选选项；若它在本用例写入合成选项之后
        // 才完成，UpdateXOptions 会按真实清单把选中值回落成「全部」（CI 上偶发 5→4）。
        // 先把共享目录加载完并缓存，构造 VM 时的加载便同步命中缓存，不再跨用例抢状态。
        var catalog = AppServices.Get<AgentCatalogService>();
        await catalog.GetAgentOptionsAsync();
        await catalog.GetModelOptionsAsync();
        await catalog.GetProjectOptionsAsync();
        await catalog.GetHostOptionsAsync();

        var filters = new FilterStateService();
        var vm = CreateShell(filters);
        var window = new TestMainWindow { DataContext = vm };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        Assert.Empty(vm.ActiveFilterChips);
        Assert.False(vm.HasActiveFilters);

        var agent = new AgentOption("claude-code", "Claude Code");
        var model = new ModelFilterOption("deepseek", "DeepSeek");
        var project = new ProjectFilterOption("/repo", "repo");
        var device = new DeviceFilterOption("dev1", "Dev 1");
        var host = new HostFilterOption("Cindy", "Cindy");
        // 选中值必须在选项清单里（两向 ComboBox 的稳定契约；临时筛选选项由导航路径追加）
        filters.UpdateAgentOptions(new[] { AgentOption.All, agent });
        filters.UpdateModelOptions(new[] { ModelFilterOption.All, model });
        filters.UpdateProjectOptions(new[] { ProjectFilterOption.All, project });
        filters.UpdateDeviceOptions(new[] { DeviceFilterOption.All, device });
        filters.UpdateHostOptions(new[] { HostFilterOption.All, host });
        filters.Agent = agent;
        filters.Model = model;
        filters.Project = project;
        filters.IsSyncEnabled = true;
        filters.Device = device;
        filters.Host = host;
        Dispatcher.UIThread.RunJobs();
        // 芯片是按 ItemsControl 生成的可视树：只跑 RunJobs 偶尔还没把容器测出来，
        // 下面数按钮会在布局完成前读到 0（CI 上偶发失败）。
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        Assert.Equal(5, vm.ActiveFilterCount);
        Assert.True(vm.HasActiveFilters);
        Assert.Equal(
            new[]
            {
                FilterDimension.Agent, FilterDimension.Model, FilterDimension.Project,
                FilterDimension.Device, FilterDimension.Host,
            },
            vm.ActiveFilterChips.Select(c => c.Dimension).ToArray());

        var topBar = window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "TopBar");
        var chipButtons = topBar.GetVisualDescendants().OfType<Button>()
            .Where(b => b.Classes.Contains("active-filter-chip"))
            .ToList();
        Assert.Equal(5, chipButtons.Count);
        Assert.Contains(
            topBar.GetVisualDescendants().OfType<Border>(),
            b => b.Classes.Contains("filter-count-badge") && b.IsEffectivelyVisible);

        // 单个芯片清除：该维回落「全部」，其余不动
        var deviceChip = vm.ActiveFilterChips.Single(c => c.Dimension == FilterDimension.Device);
        deviceChip.ClearCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(DeviceFilterOption.All, filters.Device);
        Assert.Equal(4, vm.ActiveFilterCount);

        // 关闭同步：设备维即使仍选中也不展示（查询侧同样强制本机）
        filters.IsSyncEnabled = false;
        filters.Device = new DeviceFilterOption("dev1", "Dev 1");
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(vm.ActiveFilterChips, c => c.Dimension == FilterDimension.Device);

        // 「重置全部」：五维一次回落、芯片清空；时间范围保持当前档
        // （弹层里重置按钮的可见性在 AppShellTests 的弹层测试里锁）
        vm.ResetFiltersCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Empty(vm.ActiveFilterChips);
        Assert.False(vm.HasActiveFilters);
        Assert.Equal(0, vm.ActiveFilterCount);
        Assert.Equal(AgentOption.All, filters.Agent);
        Assert.Equal(ModelFilterOption.All, filters.Model);
        Assert.Equal(ProjectFilterOption.All, filters.Project);
        Assert.Equal(DeviceFilterOption.All, filters.Device);
        Assert.Equal(HostFilterOption.All, filters.Host);
        Assert.Equal(TimeRangeOption.Default.Id, filters.TimeRange.Id);

        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Data_status_compacts_ready_state_and_surfaces_real_problems()
    {
        var filters = new FilterStateService();
        var vm = CreateShell(filters);

        // 初始：启动中（不伪装就绪），摘要与完整状态一致
        Assert.Equal(vm.DataStatusText, vm.DataStatusSummaryText);
        Assert.Contains(vm.DataStatusText, vm.DataStatusTooltip);

        // 就绪 + 已刷新：摘要只留时刻，完整「状态 · 最近更新」在 ToolTip
        vm.NoteDataSourceStatus("ok");
        vm.NoteDataRefreshed();
        Assert.NotEqual(vm.DataStatusText, vm.DataStatusSummaryText);
        Assert.DoesNotContain("最近更新", vm.DataStatusSummaryText);
        Assert.Contains(vm.LastUpdatedText, vm.DataStatusTooltip);
        Assert.Contains(vm.DataStatusText, vm.DataStatusTooltip);

        // 无数据 / 错误：摘要必须换成完整状态词（不能藏进 ToolTip）
        vm.NoteDataSourceStatus("no data");
        Assert.Equal(vm.DataStatusText, vm.DataStatusSummaryText);
        Assert.True(vm.IsDataSourceWarned);

        vm.NoteDataSourceStatus("error");
        Assert.Equal(vm.DataStatusText, vm.DataStatusSummaryText);
        Assert.True(vm.IsDataSourceError);

        // 恢复就绪：摘要重新压成时刻
        vm.NoteDataSourceStatus("ok");
        Assert.NotEqual(vm.DataStatusText, vm.DataStatusSummaryText);
    }
}
