using Tokenmetry.Infrastructure.Configuration;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Tokenmetry.App.Localization;
using Tokenmetry.App.Services;
using Tokenmetry.App.ViewModels;
using Tokenmetry.Core.Models;
using Xunit;

namespace Tokenmetry.App.Headless.Tests.Shell;

/// <summary>
/// 时间预设管理弹窗 VM（B 方案）的 headless 验证：列表装载、新建（含当前筛选起值）、
/// 命名保存、撞内置档/既有预设/名称的错误就地显示、删除二次确认、上限禁用。
/// 服务内部 UpdateTimeRangeOptions 走 Dispatcher，须 [AvaloniaFact]。
/// </summary>
public class TimePresetManagerViewModelTests
{
    private sealed class FakeStore : IAppSettingsStore
    {
        public Task<AppSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(new AppSettings());

        public Task SaveAsync(AppSettings settings, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static (FilterStateService Filters, AppSettings Settings, TimeRangePresetService Service) CreateService()
    {
        var filters = new FilterStateService();
        var settings = new AppSettings();
        var service = new TimeRangePresetService(filters, settings, new FakeStore());
        service.Load();
        return (filters, settings, service);
    }

    [AvaloniaFact]
    public void Empty_state_starts_in_new_mode()
    {
        var (filters, _, service) = CreateService();
        var vm = new TimePresetManagerViewModel(service, filters);

        Assert.True(vm.IsNew);
        Assert.True(vm.IsEmpty);
        Assert.True(vm.CanCreate);
        Assert.False(vm.CanDelete);
        Assert.Empty(vm.Rows);
        Assert.Equal($"0 / {TimeRangePresetService.MaxPresets}", vm.CountText);
    }

    [AvaloniaFact]
    public void Lists_existing_presets_and_loads_first()
    {
        var (filters, _, service) = CreateService();
        Assert.Null(service.TryAdd(RelativeRangeSpec.Rolling(14), "冲刺", out _));
        Assert.Null(service.TryAdd(RelativeRangeSpec.Week(0), null, out _));

        var vm = new TimePresetManagerViewModel(service, filters);

        Assert.Equal(2, vm.Rows.Count);
        Assert.NotNull(vm.SelectedRow);
        Assert.False(vm.IsNew);
        Assert.True(vm.CanDelete);
        Assert.Equal("冲刺", vm.NameText);
        Assert.Equal(TimePresetRangeKind.Rolling, vm.SelectedRange!.Kind);
        Assert.Equal("14", vm.RollingDaysText);
    }

    [AvaloniaFact]
    public void BeginNew_uses_current_filter_range_only_when_it_is_savable()
    {
        var (filters, _, service) = CreateService();
        var vm = new TimePresetManagerViewModel(service, filters);

        // 内置档：不能照抄（否则一保存就撞内置档），回退最近 14 天
        filters.TimeRange = TimeRangeOption.Last7Days;
        vm.BeginNewCommand.Execute(null);
        Assert.Equal(TimePresetRangeKind.Rolling, vm.SelectedRange!.Kind);
        Assert.Equal("14", vm.RollingDaysText);

        // 非内置档且非预设的自定义范围：沿用
        filters.TimeRange = new TimeRangeOption("manual-week", RelativeRangeSpec.Week(-1));
        vm.BeginNewCommand.Execute(null);
        Assert.Equal(TimePresetRangeKind.LastWeek, vm.SelectedRange!.Kind);
    }

    [AvaloniaFact]
    public void Save_creates_named_preset_and_selects_it()
    {
        var (filters, settings, service) = CreateService();
        var vm = new TimePresetManagerViewModel(service, filters);

        vm.BeginNewCommand.Execute(null);
        vm.NameText = "冲刺";
        vm.SelectedRange = vm.RangeChoices.Single(c => c.Kind == TimePresetRangeKind.Rolling);
        vm.RollingDaysText = "21";
        vm.SaveCommand.Execute(null);

        Assert.Null(vm.ErrorText);
        var preset = Assert.Single(settings.CustomTimePresets);
        Assert.Equal("冲刺", preset.Name);
        Assert.Equal(21, preset.Days);
        Assert.Single(vm.Rows);
        Assert.False(vm.IsNew);
        Assert.NotNull(vm.SelectedRow);
    }

    [AvaloniaFact]
    public void Save_rejects_range_already_covered_by_builtin()
    {
        var (filters, settings, service) = CreateService();
        var vm = new TimePresetManagerViewModel(service, filters);

        vm.BeginNewCommand.Execute(null);
        vm.SelectedRange = vm.RangeChoices.Single(c => c.Kind == TimePresetRangeKind.ThisMonth);
        Assert.True(vm.IsRangeBuiltIn); // 提前提示，不等点保存才报错
        vm.SaveCommand.Execute(null);

        Assert.NotNull(vm.ErrorText);
        Assert.Empty(settings.CustomTimePresets);
    }

    [AvaloniaFact]
    public void Save_rejects_duplicate_existing_preset()
    {
        var (filters, settings, service) = CreateService();
        Assert.Null(service.TryAdd(RelativeRangeSpec.Rolling(14), null, out _));
        var vm = new TimePresetManagerViewModel(service, filters);

        vm.BeginNewCommand.Execute(null);
        vm.SelectedRange = vm.RangeChoices.Single(c => c.Kind == TimePresetRangeKind.Rolling);
        vm.RollingDaysText = "14";
        vm.SaveCommand.Execute(null);

        Assert.NotNull(vm.ErrorText);
        Assert.Single(settings.CustomTimePresets);
    }

    [AvaloniaFact]
    public void Edit_saves_name_and_range()
    {
        var (filters, settings, service) = CreateService();
        Assert.Null(service.TryAdd(RelativeRangeSpec.Rolling(14), "A", out _));
        var vm = new TimePresetManagerViewModel(service, filters);

        vm.NameText = "B";
        vm.SelectedRange = vm.RangeChoices.Single(c => c.Kind == TimePresetRangeKind.Rolling);
        vm.RollingDaysText = "21";
        vm.SaveCommand.Execute(null);

        Assert.Null(vm.ErrorText);
        var preset = Assert.Single(settings.CustomTimePresets);
        Assert.Equal("B", preset.Name);
        Assert.Equal(21, preset.Days);
        Assert.Equal("B", Assert.Single(vm.Rows).DisplayName);
    }

    [AvaloniaFact]
    public void Delete_needs_second_click()
    {
        var (filters, settings, service) = CreateService();
        Assert.Null(service.TryAdd(RelativeRangeSpec.Rolling(14), null, out _));
        var vm = new TimePresetManagerViewModel(service, filters);

        vm.DeleteCommand.Execute(null);
        Assert.True(vm.IsDeleteConfirming);
        Assert.Equal(Translations.Instance.TimePresetDeleteConfirm, vm.DeleteLabel);
        Assert.Single(settings.CustomTimePresets);

        vm.DeleteCommand.Execute(null);
        Assert.Empty(settings.CustomTimePresets);
        Assert.Empty(vm.Rows);
        Assert.True(vm.IsNew);
    }

    [AvaloniaFact]
    public void Create_is_disabled_at_limit()
    {
        var (filters, settings, service) = CreateService();
        for (var i = 0; i < TimeRangePresetService.MaxPresets; i++)
        {
            settings.CustomTimePresets.Add(new RelativeRangePresetSetting
            {
                Id = $"preset:p{i}",
                Kind = nameof(RelativeRangeKind.RollingDays),
                Days = 10 + i,
            });
        }
        service.Load();

        var vm = new TimePresetManagerViewModel(service, filters);

        Assert.False(vm.CanCreate);
        Assert.Equal(
            $"{TimeRangePresetService.MaxPresets} / {TimeRangePresetService.MaxPresets}",
            vm.CountText);
    }

    [AvaloniaFact]
    public void Preview_follows_range_and_days_and_hides_days_for_calendar_ranges()
    {
        var (filters, _, service) = CreateService();
        var vm = new TimePresetManagerViewModel(service, filters);

        vm.SelectedRange = vm.RangeChoices.Single(c => c.Kind == TimePresetRangeKind.Rolling);
        vm.RollingDaysText = "14";
        Assert.True(vm.IsRolling);
        Assert.NotEqual("—", vm.PreviewText);

        vm.SelectedRange = vm.RangeChoices.Single(c => c.Kind == TimePresetRangeKind.ThisMonth);
        Assert.False(vm.IsRolling);
        Assert.NotEqual("—", vm.PreviewText);
    }
}
