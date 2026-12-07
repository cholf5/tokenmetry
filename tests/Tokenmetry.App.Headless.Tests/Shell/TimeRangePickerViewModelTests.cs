using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Tokenmetry.App.Services;
using Tokenmetry.App.ViewModels;
using Tokenmetry.Core.Models;
using Xunit;

namespace Tokenmetry.App.Headless.Tests.Shell;

/// <summary>
/// 顶栏时间范围选择器 VM（D-020/B 方案）的 headless 契约：预设服务未注入时管理入口诚实隐藏
/// （选择面照常），注入后暴露服务供控件代码后置打开独立管理弹窗。选择/管理逻辑已不在本 VM，
/// 预设的增删改由 TimePresetManagerViewModelTests 覆盖。
/// </summary>
public class TimeRangePickerViewModelTests
{
    private sealed class FakeStore : IAppSettingsStore
    {
        public Task<AppSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(new AppSettings());

        public Task SaveAsync(AppSettings settings, CancellationToken ct = default) => Task.CompletedTask;
    }

    [AvaloniaFact]
    public void Without_preset_service_manage_entry_hidden_but_selection_works()
    {
        var filters = new FilterStateService();
        var vm = new TimeRangePickerViewModel(filters, presets: null);

        Assert.False(vm.IsManageAvailable);
        Assert.Null(vm.PresetService);
        Assert.Same(filters, vm.FilterState);
        Assert.Same(TimeRangeOption.Default, filters.TimeRange); // 选择绑定面完好
    }

    [AvaloniaFact]
    public void With_preset_service_exposes_manage_entry()
    {
        var filters = new FilterStateService();
        var presets = new TimeRangePresetService(filters, new AppSettings(), new FakeStore());
        var vm = new TimeRangePickerViewModel(filters, presets);

        Assert.True(vm.IsManageAvailable);
        Assert.Same(presets, vm.PresetService);
    }
}
