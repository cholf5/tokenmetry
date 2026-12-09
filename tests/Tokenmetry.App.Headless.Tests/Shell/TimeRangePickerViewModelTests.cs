using Tokenmetry.Infrastructure.Configuration;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Tokenmetry.App.Services;
using Tokenmetry.App.ViewModels;
using Tokenmetry.Core.Models;
using Xunit;

namespace Tokenmetry.App.Headless.Tests.Shell;

/// <summary>
/// 顶栏时间范围选择器 VM（D-020 / 自定义范围 drill-in）的 headless 契约：
/// 预设服务未注入时管理入口诚实隐藏；档位清单排除自定义哨兵；面板草稿的预填、输入校验、
/// 日历同步、应用（原子切档 + 单轮查询信号）与取消丢弃。
/// </summary>
public class TimeRangePickerViewModelTests
{
    private sealed class FakeStore : IAppSettingsStore
    {
        public Task<AppSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(new AppSettings());

        public Task SaveAsync(AppSettings settings, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static TimeRangePickerViewModel Create(out FilterStateService filters)
    {
        filters = new FilterStateService();
        return new TimeRangePickerViewModel(filters, presets: null);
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

    [AvaloniaFact]
    public void Preset_options_exclude_custom_sentinel()
    {
        var vm = Create(out _);

        Assert.Equal(TimeRangeOption.BuiltIns.Count, vm.PresetOptions.Count);
        Assert.DoesNotContain(vm.PresetOptions, o => o.IsCustom);
    }

    [AvaloniaFact]
    public void Opening_custom_panel_prefills_the_current_preset_window()
    {
        var vm = Create(out _);
        var today = DateTime.Today;

        vm.OpenCustomPanelCommand.Execute(null);

        Assert.True(vm.IsCustomPanelOpen);
        Assert.Equal(today.AddDays(-6), vm.DraftFromDate);
        Assert.Equal(today, vm.DraftToDate);
        Assert.True(vm.CanApplyCustom);
    }

    [AvaloniaFact]
    public void Opening_custom_panel_keeps_existing_custom_dates()
    {
        var filters = new FilterStateService
        {
            CustomFromDate = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero),
            CustomToDate = new DateTimeOffset(2026, 2, 8, 0, 0, 0, TimeSpan.Zero),
            TimeRange = TimeRangeOption.Custom,
        };
        var vm = new TimeRangePickerViewModel(filters, presets: null);

        vm.OpenCustomPanelCommand.Execute(null);

        Assert.Equal(new DateTime(2026, 2, 1), vm.DraftFromDate);
        Assert.Equal(new DateTime(2026, 2, 8), vm.DraftToDate);
    }

    [AvaloniaFact]
    public void Typing_dates_updates_draft_and_enables_apply()
    {
        var vm = Create(out _);
        vm.OpenCustomPanelCommand.Execute(null);

        vm.DraftFromText = "2026-02-01";
        vm.DraftToText = "2026-02-08";

        Assert.Equal(new DateTime(2026, 2, 1), vm.DraftFromDate);
        Assert.Equal(new DateTime(2026, 2, 8), vm.DraftToDate);
        Assert.True(vm.CanApplyCustom);
        Assert.False(vm.HasValidationError);
    }

    [AvaloniaFact]
    public void Reversed_dates_block_apply_until_fixed()
    {
        var vm = Create(out var filters);
        vm.OpenCustomPanelCommand.Execute(null);

        vm.DraftFromText = "2026-12-10";
        vm.DraftToText = "2026-12-01";

        Assert.False(vm.CanApplyCustom);
        Assert.False(vm.TryApplyCustom());
        Assert.True(vm.HasValidationError);
        Assert.False(filters.IsCustomRange);

        vm.DraftToText = "2026-12-20";
        Assert.True(vm.CanApplyCustom);
        Assert.True(vm.TryApplyCustom());
        Assert.True(filters.IsCustomRange);
    }

    [AvaloniaFact]
    public void Validation_text_waits_for_blur_or_apply()
    {
        var vm = Create(out _);
        vm.OpenCustomPanelCommand.Execute(null);

        vm.DraftFromText = "2026-12-10";
        vm.DraftToText = "2026-12-01";

        // 打字途中不提前报错：消息存在，但可见性门控在 ShowValidation。
        Assert.NotEmpty(vm.ValidationMessage);
        Assert.False(vm.HasValidationError);

        vm.ShowDraftValidation(); // 失焦等价路径
        Assert.True(vm.HasValidationError);
    }

    [AvaloniaFact]
    public void Applying_custom_range_switches_filter_and_emits_one_query_signal()
    {
        var vm = Create(out var filters);
        vm.OpenCustomPanelCommand.Execute(null);
        vm.DraftFromText = "2026-02-01";
        vm.DraftToText = "2026-02-08";

        var querySignals = 0;
        filters.PropertyChanged += (_, e) =>
        {
            if (FilterStateService.AffectsQueries(e.PropertyName))
            {
                querySignals++;
            }
        };

        Assert.True(vm.TryApplyCustom());

        Assert.Equal(1, querySignals);
        Assert.True(filters.IsCustomRange);
        Assert.Equal(new DateOnly(2026, 2, 1), DateOnly.FromDateTime(filters.CustomFromDate!.Value.Date));
        Assert.Equal(new DateOnly(2026, 2, 8), DateOnly.FromDateTime(filters.CustomToDate!.Value.Date));
        Assert.False(vm.IsCustomPanelOpen);
        Assert.True(vm.HasCustomEntrySummary);
        Assert.Contains("2026", vm.CustomEntrySummary); // 区间副行使用当前区域短日期，至少包含年份
    }

    [AvaloniaFact]
    public void Applying_requires_at_least_one_endpoint()
    {
        var vm = Create(out var filters);
        vm.OpenCustomPanelCommand.Execute(null);
        vm.DraftFromText = string.Empty;
        vm.DraftToText = string.Empty;

        Assert.False(vm.CanApplyCustom);
        Assert.False(vm.TryApplyCustom());
        Assert.False(filters.IsCustomRange);
    }

    [AvaloniaFact]
    public void One_sided_range_is_allowed()
    {
        var vm = Create(out var filters);
        vm.OpenCustomPanelCommand.Execute(null);
        vm.DraftFromText = "2026-02-01";
        vm.DraftToText = string.Empty;

        Assert.True(vm.CanApplyCustom);
        Assert.True(vm.TryApplyCustom());
        Assert.NotNull(filters.CustomFromDate);
        Assert.Null(filters.CustomToDate);
    }

    [AvaloniaFact]
    public void Cancelling_discards_draft_without_changing_filter()
    {
        var vm = Create(out var filters);
        vm.OpenCustomPanelCommand.Execute(null);
        vm.DraftFromText = "2026-02-01";
        vm.DraftToText = "2026-02-08";

        vm.ResetCustomPanel();

        Assert.False(vm.IsCustomPanelOpen);
        Assert.Null(vm.DraftFromDate);
        Assert.Null(vm.DraftToDate);
        Assert.False(filters.IsCustomRange);
    }

    [AvaloniaFact]
    public void Calendar_selection_orders_the_range()
    {
        var vm = Create(out _);
        vm.OpenCustomPanelCommand.Execute(null);

        vm.SetDraftFromCalendar([new DateTime(2026, 2, 8), new DateTime(2026, 2, 1)]);

        Assert.Equal(new DateTime(2026, 2, 1), vm.DraftFromDate);
        Assert.Equal(new DateTime(2026, 2, 8), vm.DraftToDate);
        Assert.Equal("2026-02-01", vm.DraftFromText);
        Assert.Equal("2026-02-08", vm.DraftToText);
    }

    [AvaloniaFact]
    public void Selected_preset_is_null_while_custom_is_active()
    {
        var vm = Create(out var filters);

        filters.ApplyCustomRange(
            new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 2, 8, 0, 0, 0, TimeSpan.Zero));

        Assert.Null(vm.SelectedPreset);
        Assert.True(vm.IsCustomActive);

        vm.SelectedPreset = TimeRangeOption.Last30Days;
        Assert.Equal("Last30Days", filters.TimeRange.Id);
        Assert.NotNull(vm.SelectedPreset);
    }
}
