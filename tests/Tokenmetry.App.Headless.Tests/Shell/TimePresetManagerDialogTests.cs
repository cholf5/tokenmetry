using Tokenmetry.Infrastructure.Configuration;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Tokenmetry.App.Localization;
using Tokenmetry.App.Services;
using Tokenmetry.App.ViewModels;
using Tokenmetry.App.Views;
using Tokenmetry.Core.Models;
using Xunit;

namespace Tokenmetry.App.Headless.Tests.Shell;

/// <summary>
/// 时间预设管理弹窗的 headless 渲染契约：独立窗口能真实建树、列表/名称/范围控件绑定到 VM，
/// 空态提示在无预设时可见。断言与具体文案取值解耦（文案统一引用 Translations.Instance）。
/// </summary>
public class TimePresetManagerDialogTests
{
    private sealed class FakeStore : IAppSettingsStore
    {
        public Task<AppSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(new AppSettings());

        public Task SaveAsync(AppSettings settings, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static TimeRangePresetService CreateService(out FilterStateService filters)
    {
        filters = new FilterStateService();
        var service = new TimeRangePresetService(filters, new AppSettings(), new FakeStore());
        service.Load();
        return service;
    }

    [AvaloniaFact]
    public void Dialog_renders_preset_list_and_editor_bindings()
    {
        var service = CreateService(out var filters);
        Assert.Null(service.TryAdd(RelativeRangeSpec.Rolling(14), "冲刺", out _));

        var dialog = new TimePresetManagerDialog
        {
            DataContext = new TimePresetManagerViewModel(service, filters),
        };
        dialog.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var list = dialog.FindControl<ListBox>("PresetList");
        Assert.NotNull(list);
        var row = Assert.IsType<TimePresetRow>(Assert.Single(list!.Items.Cast<object>()));
        Assert.Equal("冲刺", row.DisplayName);

        var nameBox = dialog.FindControl<TextBox>("PresetNameBox");
        Assert.Equal("冲刺", nameBox!.Text);

        var rangeBox = dialog.FindControl<ComboBox>("PresetRangeBox");
        var choice = Assert.IsType<TimePresetRangeChoice>(rangeBox!.SelectedItem);
        Assert.Equal(TimePresetRangeKind.Rolling, choice.Kind);

        Assert.True(dialog.FindControl<Button>("SavePresetButton")!.IsDefault);

        dialog.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Dialog_shows_empty_hint_without_presets()
    {
        var service = CreateService(out var filters);
        var dialog = new TimePresetManagerDialog
        {
            DataContext = new TimePresetManagerViewModel(service, filters),
        };
        dialog.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var empty = dialog.GetVisualDescendants().OfType<TextBlock>()
            .Single(text => text.Text == Translations.Instance.TimePresetEmpty);
        Assert.True(empty.IsVisible);

        dialog.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }
}
