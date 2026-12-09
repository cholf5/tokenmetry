using Tokenmetry.Infrastructure.Configuration;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Tokenmetry.App.Localization;
using Tokenmetry.App.Services;
using Tokenmetry.Core.Models;
using Xunit;

namespace Tokenmetry.App.Headless.Tests.Shell;

/// <summary>
/// 用户自定义相对时间预设服务（D-020）的 headless 验证：装载（未知 Kind 如实跳过、预设置顶）、
/// 封闭范围词表校验（域内/去重/名称唯一/上限，错误文案已本地化）、名称与范围的编辑、
/// 删除后选中档回落默认档、即存落盘。UpdateTimeRangeOptions 经 Dispatcher 通知，
/// 须在 [AvaloniaFact] 下执行（同 FilterStateServiceTests）。
/// </summary>
public class TimeRangePresetServiceTests
{
    private sealed class FakeStore : IAppSettingsStore
    {
        public int SaveCount { get; private set; }

        public Task<AppSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(new AppSettings());

        public Task SaveAsync(AppSettings settings, CancellationToken ct = default)
        {
            SaveCount++;
            return Task.CompletedTask;
        }
    }

    private static (FilterStateService Filters, AppSettings Settings, FakeStore Store, TimeRangePresetService Service) Create(
        AppSettings? settings = null)
    {
        var store = new FakeStore();
        var appSettings = settings ?? new AppSettings();
        var filters = new FilterStateService();
        var service = new TimeRangePresetService(filters, appSettings, store);
        return (filters, appSettings, store, service);
    }

    [AvaloniaFact]
    public void Load_builds_options_builtins_custom_then_preset_with_header()
    {
        // 装载只按 Kind 词表与 Id 形状过滤：未知 Kind / 无 preset: 前缀的历史条目如实跳过（不抛、不修写）
        var (filters, _, _, service) = Create(new AppSettings
        {
            CustomTimePresets =
            [
                new RelativeRangePresetSetting { Id = "preset:w1", Kind = "Week", Offset = 0, Name = "冲刺" },
                new RelativeRangePresetSetting { Id = "preset:bad", Kind = "Quarter", Offset = -1 },
                new RelativeRangePresetSetting { Id = "bogus", Kind = "Month", Offset = -1 },
            ],
        });

        service.Load();

        Assert.Equal(8 + 1 + 1, filters.TimeRangeOptions.Count); // 内置 8 + 自定义哨兵 + 合法预设 1
        var preset = Assert.Single(filters.TimeRangeOptions, o => o.IsPreset);
        Assert.Equal("preset:w1", preset.Id);
        Assert.Equal("冲刺", preset.Label);
        Assert.Equal(RelativeRangeSpec.Week(0), preset.Spec);
        Assert.Same(TimeRangeOption.Custom, filters.TimeRangeOptions[8]); // 自定义日期属于内置选择区
        Assert.Same(preset, filters.TimeRangeOptions[^1]); // 用户预设排在内置区之后
        Assert.True(preset.ShowPresetHeader); // 第一行负责画分隔线与「我的预设」小标题
    }

    [AvaloniaFact]
    public void Load_marks_only_first_preset_with_section_header()
    {
        var (filters, _, _, service) = Create(new AppSettings
        {
            CustomTimePresets =
            [
                new RelativeRangePresetSetting { Id = "preset:a", Kind = "Week", Offset = 0 },
                new RelativeRangePresetSetting { Id = "preset:b", Kind = "RollingDays", Days = 14 },
            ],
        });

        service.Load();

        var presets = filters.TimeRangeOptions.Where(o => o.IsPreset).ToList();
        Assert.Equal(2, presets.Count);
        Assert.True(presets[0].ShowPresetHeader);
        Assert.False(presets[1].ShowPresetHeader);
    }

    [AvaloniaFact]
    public void TryAdd_persists_and_appends_option()
    {
        var (filters, settings, store, service) = Create();
        service.Load();

        var error = service.TryAdd(RelativeRangeSpec.Week(0), null, out var createdId);

        Assert.Null(error);
        Assert.NotNull(createdId);
        var preset = filters.TimeRangeOptions.Single(o => o.IsPreset);
        Assert.Equal(RelativeRangeSpec.Week(0), preset.Spec);
        Assert.Single(settings.CustomTimePresets);
        Assert.Equal(1, store.SaveCount);
    }

    [AvaloniaFact]
    public void TryAdd_rejects_out_of_domain_days()
    {
        var (filters, settings, _, service) = Create();
        service.Load();

        Assert.NotNull(service.TryAdd(RelativeRangeSpec.Rolling(1), null, out _));
        Assert.NotNull(service.TryAdd(RelativeRangeSpec.Rolling(366), null, out _));
        Assert.Empty(settings.CustomTimePresets);
        Assert.DoesNotContain(filters.TimeRangeOptions, o => o.IsPreset);
    }

    [AvaloniaFact]
    public void TryAdd_rejects_duplicates_against_builtins_and_existing_presets()
    {
        var (_, settings, _, service) = Create();
        service.Load();

        // 与内置档同语义（Month(0)=本月）拒绝；与既有预设 Week(0) 重复也拒绝（去重键忽略 Days）
        Assert.NotNull(service.TryAdd(RelativeRangeSpec.Month(0), null, out _));
        Assert.Null(service.TryAdd(RelativeRangeSpec.Week(0), null, out _));
        Assert.NotNull(service.TryAdd(RelativeRangeSpec.Week(0), null, out _));

        Assert.Single(settings.CustomTimePresets); // 仅 Week(0) 落库，其余两次均被拒
    }

    [AvaloniaFact]
    public void TryAdd_enforces_preset_limit()
    {
        var (filters, settings, _, service) = Create();
        service.Load();

        // 造满 6 个（直接写 settings + 重装载，绕过 TryAdd 的逐个流程）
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

        // 用一个不与内置档/既有预设重复的范围撞上限
        var error = service.TryAdd(RelativeRangeSpec.Rolling(99), null, out _);

        Assert.NotNull(error);
        Assert.Equal(TimeRangePresetService.MaxPresets, settings.CustomTimePresets.Count);
        Assert.Equal(TimeRangePresetService.MaxPresets, filters.TimeRangeOptions.Count(o => o.IsPreset));
    }

    [AvaloniaFact]
    public void TryAdd_trims_name_and_rejects_name_collisions()
    {
        var (_, settings, _, service) = Create();
        service.Load();

        Assert.Null(service.TryAdd(RelativeRangeSpec.Rolling(14), "  冲刺  ", out _));
        Assert.Equal("冲刺", Assert.Single(settings.CustomTimePresets).Name);

        // 名称宽松忽略大小写；空名不参与唯一性（范围去重已保证语义不重复）
        Assert.Null(service.TryAdd(RelativeRangeSpec.Rolling(21), "Sprint", out _));
        Assert.NotNull(service.TryAdd(RelativeRangeSpec.Rolling(28), "sprint", out _));
        Assert.Equal(2, settings.CustomTimePresets.Count);
    }

    [AvaloniaFact]
    public void TryUpdate_changes_name_and_range_but_keeps_id()
    {
        var (_, settings, store, service) = Create();
        service.Load();
        Assert.Null(service.TryAdd(RelativeRangeSpec.Rolling(14), "冲刺", out var id));
        var saveCount = store.SaveCount;

        var error = service.TryUpdate(id!, RelativeRangeSpec.Rolling(21), "冲刺二期");

        Assert.Null(error);
        var preset = Assert.Single(settings.CustomTimePresets);
        Assert.Equal(id, preset.Id);
        Assert.Equal("冲刺二期", preset.Name);
        Assert.Equal(21, preset.Days);
        Assert.Equal(saveCount + 1, store.SaveCount);
    }

    [AvaloniaFact]
    public void TryUpdate_rejects_another_builtin_range_but_allows_renaming_legacy_duplicate()
    {
        var (_, settings, _, service) = Create(new AppSettings
        {
            CustomTimePresets =
            [
                // 旧版/手改数据可能与内置档同义：只改名称允许保存，改到另一个内置档才拒绝
                new RelativeRangePresetSetting
                {
                    Id = "preset:legacy",
                    Name = "旧名",
                    Kind = nameof(RelativeRangeKind.Month),
                    Offset = 0,
                },
            ],
        });
        service.Load();

        Assert.Null(service.TryUpdate("preset:legacy", RelativeRangeSpec.Month(0), "新名"));
        Assert.NotNull(service.TryUpdate("preset:legacy", RelativeRangeSpec.Month(-1), "新名"));
        Assert.Equal("新名", Assert.Single(settings.CustomTimePresets).Name);
    }

    [AvaloniaFact]
    public void TryUpdate_rejects_duplicate_range_and_duplicate_name()
    {
        var (_, settings, _, service) = Create();
        service.Load();
        Assert.Null(service.TryAdd(RelativeRangeSpec.Rolling(14), "A", out var idA));
        Assert.Null(service.TryAdd(RelativeRangeSpec.Rolling(21), "B", out var idB));

        Assert.NotNull(service.TryUpdate(idB!, RelativeRangeSpec.Rolling(14), "B"));
        Assert.NotNull(service.TryUpdate(idB!, RelativeRangeSpec.Rolling(21), "a"));
        Assert.Equal(2, settings.CustomTimePresets.Count);
    }

    [AvaloniaFact]
    public void Remove_deletes_option_and_falls_back_selection_to_default()
    {
        var (filters, settings, _, service) = Create();
        service.Load();
        Assert.Null(service.TryAdd(RelativeRangeSpec.Week(0), null, out _));
        var preset = filters.TimeRangeOptions.Single(o => o.IsPreset);
        filters.TimeRange = preset;

        service.Remove(preset.Id);

        Assert.Empty(settings.CustomTimePresets);
        Assert.DoesNotContain(filters.TimeRangeOptions, o => o.IsPreset);
        Assert.Same(TimeRangeOption.Default, filters.TimeRange); // 删除选中档 → 回落契约
    }

    [AvaloniaFact]
    public void Remove_unknown_id_is_idempotent_noop()
    {
        var (filters, settings, _, service) = Create();
        service.Load();
        Assert.Null(service.TryAdd(RelativeRangeSpec.Week(0), null, out _));

        service.Remove("preset:none");

        Assert.Single(settings.CustomTimePresets);
        Assert.Single(filters.TimeRangeOptions, o => o.IsPreset);
    }
}
