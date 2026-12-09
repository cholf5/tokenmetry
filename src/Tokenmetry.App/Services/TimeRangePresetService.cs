using Tokenmetry.Infrastructure.Configuration;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tokenmetry.App.Localization;
using Tokenmetry.Core.Models;

namespace Tokenmetry.App.Services;

/// <summary>
/// 用户自定义相对时间范围预设的单点管理（D-020）：从 AppSettings 装载进
/// <see cref="FilterStateService"/> 选项清单、增删改（校验 + 即存，best-effort 落盘同
/// FilterStatePersistence 语义）、整体替换选项清单。校验为<b>封闭范围词表</b>：
/// <see cref="RelativeRangeSpec.IsValid"/> 域内 + 与内置档/既有预设去重（<see cref="RelativeRangeSpec.DedupKey"/>）
/// + 数量上限（<see cref="MaxPresets"/>） + 可选用户名称唯一。范围标签仍自动生成；名称是用户数据，
/// 不翻译、不参与 i18n。装载时未知 Kind 的历史条目如实跳过（不抛、不修写）。
/// 与 FilterStatePersistence 共享同一 AppSettings 单例与 store：两处保存都整文件原子替换，
/// last-writer-wins 且内容收敛（都基于同一内存单例），语义见 FilterStatePersistence 类型说明。
/// </summary>
public sealed class TimeRangePresetService
{
    /// <summary>预设数量上限：选择器里保持在可扫读规模，超限时添加如实报错。</summary>
    public const int MaxPresets = 6;

    private readonly FilterStateService _filters;
    private readonly AppSettings _settings;
    private readonly IAppSettingsStore _store;
    private readonly SemaphoreSlim _saveGate = new(1, 1);

    public TimeRangePresetService(FilterStateService filters, AppSettings settings, IAppSettingsStore store)
    {
        _filters = filters ?? throw new ArgumentNullException(nameof(filters));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        // settings.json 可被手改成 "customTimePresets": null——本类型与启动装载都假定非空清单。
        _settings.CustomTimePresets ??= new List<RelativeRangePresetSetting>();
    }

    /// <summary>当前生效的预设选项（选择器清单的预设子集；管理弹窗的数据源）。</summary>
    public IReadOnlyList<TimeRangeOption> Presets =>
        _filters.TimeRangeOptions.Where(o => o.IsPreset).ToList();

    /// <summary>启动装载：settings 里的预设投影 → 选项实例，组装「预设 + 内置档 + 自定义哨兵」清单。
    /// 必须先于 FilterStatePersistence.Apply 调用（持久化的选中 Id 可指向预设）。未知 Kind 如实跳过。</summary>
    public void Load()
    {
        RebuildOptions();
    }

    /// <summary>
    /// 添加预设。成功返回 null、写入 <paramref name="createdId"/> 并即存 + 刷新选项清单；
    /// 失败返回错误文案（已本地化，供管理表单就地显示），不产生任何副作用。
    /// 校验序：范围域 → 与内置档重复 → 与既有预设重复 → 名称占用 → 数量上限。
    /// </summary>
    public string? TryAdd(RelativeRangeSpec spec, string? name, out string? createdId)
    {
        createdId = null;
        if (!spec.IsValid)
        {
            return InvalidRangeError(spec);
        }

        if (IsBuiltIn(spec))
        {
            return Translations.Instance.TimePresetErrorBuiltIn;
        }

        if (HasPresetWithKey(spec.DedupKey, excludeId: null))
        {
            return Translations.Instance.TimePresetErrorDuplicate;
        }

        var normalizedName = NormalizeName(name);
        if (normalizedName is not null && IsNameTaken(normalizedName, excludeId: null))
        {
            return Translations.Instance.TimePresetErrorNameTaken;
        }

        // 只把能投影成合法范围的条目计入上限：手改/旧同步留下的坏条目不该占名额
        if (_settings.CustomTimePresets.Count(preset => ToSpec(preset) is not null) >= MaxPresets)
        {
            return string.Format(Translations.Instance.TimePresetErrorLimit, MaxPresets);
        }

        var id = $"{TimeRangeOption.PresetPrefix}{Guid.NewGuid():N}";
        _settings.CustomTimePresets.Add(new RelativeRangePresetSetting
        {
            Id = id,
            Name = normalizedName,
            Kind = spec.Kind.ToString(),
            Offset = spec.Offset,
            Days = spec.Days,
        });
        createdId = id;
        RebuildOptions();
        _ = PersistAsync();
        return null;
    }

    /// <summary>
    /// 修改预设（名称与范围；Id 不变）。校验语义同 <see cref="TryAdd"/>，但去重与名称占用排除自身；
    /// 历史条目若本来就与内置档同义（手改/旧同步），仅改名称时允许保存，改成另一个内置档才拒绝。
    /// </summary>
    public string? TryUpdate(string id, RelativeRangeSpec spec, string? name)
    {
        var existing = _settings.CustomTimePresets.FirstOrDefault(p => p.Id == id);
        if (existing is null)
        {
            return Translations.Instance.TimePresetErrorInvalid;
        }

        if (!spec.IsValid)
        {
            return InvalidRangeError(spec);
        }

        var previousSpec = ToSpec(existing);
        if ((previousSpec is null || spec.DedupKey != previousSpec.DedupKey) && IsBuiltIn(spec))
        {
            return Translations.Instance.TimePresetErrorBuiltIn;
        }

        if (HasPresetWithKey(spec.DedupKey, excludeId: id))
        {
            return Translations.Instance.TimePresetErrorDuplicate;
        }

        var normalizedName = NormalizeName(name);
        if (normalizedName is not null && IsNameTaken(normalizedName, excludeId: id))
        {
            return Translations.Instance.TimePresetErrorNameTaken;
        }

        existing.Name = normalizedName;
        existing.Kind = spec.Kind.ToString();
        existing.Offset = spec.Offset;
        existing.Days = spec.Days;
        RebuildOptions();
        _ = PersistAsync();
        return null;
    }

    /// <summary>删除预设（按稳定 Id）。Id 不存在时 no-op（幂等）；删除后选项清单整体替换，
    /// 若被删的是当前选中档，FilterStateService 按其回落契约落到默认档。</summary>
    public void Remove(string presetId)
    {
        if (_settings.CustomTimePresets.RemoveAll(p => p.Id == presetId) == 0)
        {
            return;
        }

        RebuildOptions();
        _ = PersistAsync();
    }

    /// <summary>按当前 settings 投影组装完整清单（内置 → 自定义哨兵 → 用户预设）。
    /// 用户预设放在内置档之后、以第一行的顶部隔线与「我的预设」小标题分区；列表高度已放宽，
    /// 预设仍在同一可选中清单里（旧版把预设塞在不可点的管理区，才出现“只能选第一个”）。</summary>
    private void RebuildOptions()
    {
        var presets = _settings.CustomTimePresets
            .Select(ToOption)
            .Where(o => o is not null)
            .Cast<TimeRangeOption>()
            .ToList();
        if (presets.Count > 0)
        {
            presets[0].ShowPresetHeader = true;
        }

        _filters.UpdateTimeRangeOptions([.. TimeRangeOption.BuiltIns, TimeRangeOption.Custom, .. presets]);
    }

    /// <summary>投影 → 选项实例；null 条目与未知 Kind（settings.json 手改/旧版本）如实跳过返回 null。</summary>
    private static TimeRangeOption? ToOption(RelativeRangePresetSetting? preset)
    {
        if (preset is null
            || string.IsNullOrEmpty(preset.Id)
            || !preset.Id.StartsWith(TimeRangeOption.PresetPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        return ToSpec(preset) is { } spec
            ? new TimeRangeOption(preset.Id, spec, NormalizeName(preset.Name))
            : null;
    }

    /// <summary>持久化投影 → 相对范围；未知 Kind / 越界参数返回 null（装载处如实跳过）。</summary>
    private static RelativeRangeSpec? ToSpec(RelativeRangePresetSetting preset)
    {
        var spec = preset.Kind switch
        {
            nameof(RelativeRangeKind.RollingDays) => RelativeRangeSpec.Rolling(preset.Days),
            nameof(RelativeRangeKind.SingleDay) => RelativeRangeSpec.SingleDay(preset.Offset),
            nameof(RelativeRangeKind.Week) => RelativeRangeSpec.Week(preset.Offset),
            nameof(RelativeRangeKind.Month) => RelativeRangeSpec.Month(preset.Offset),
            _ => null,
        };
        return spec is { IsValid: true } ? spec : null;
    }

    /// <summary>是否与内置档同义（内置档已覆盖就不该再建预设）。</summary>
    private static bool IsBuiltIn(RelativeRangeSpec spec) =>
        TimeRangeOption.BuiltIns.Any(o => o.Spec is { } builtIn && builtIn.DedupKey == spec.DedupKey);

    /// <summary>去重键是否已被其他预设占用。</summary>
    private bool HasPresetWithKey((RelativeRangeKind Kind, int Offset, int Days) key, string? excludeId) =>
        _settings.CustomTimePresets.Any(preset =>
            (excludeId is null || preset.Id != excludeId)
            && ToSpec(preset) is { } spec
            && spec.DedupKey == key);

    /// <summary>名称是否已被其他预设占用（宽松忽略大小写；空名不参与）。</summary>
    private bool IsNameTaken(string name, string? excludeId) =>
        _settings.CustomTimePresets.Any(preset =>
            (excludeId is null || preset.Id != excludeId)
            && !string.IsNullOrWhiteSpace(preset.Name)
            && string.Equals(preset.Name.Trim(), name, StringComparison.OrdinalIgnoreCase));

    /// <summary>名称归一：trim、空串 → null、超长截到 <see cref="RelativeRangePresetSetting.MaxNameLength"/>。</summary>
    private static string? NormalizeName(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Length <= RelativeRangePresetSetting.MaxNameLength
            ? trimmed
            : trimmed[..RelativeRangePresetSetting.MaxNameLength];
    }

    private static string InvalidRangeError(RelativeRangeSpec spec) =>
        spec.Kind == RelativeRangeKind.RollingDays
            ? Translations.Instance.TimePresetErrorDays
            : Translations.Instance.TimePresetErrorInvalid;

    /// <summary>单飞行 gate 串行化的 best-effort 落盘（语义同 FilterStatePersistence：磁盘失败不阻断
    /// UI 已生效的更改，打最小诊断，后续任一更改会继续尝试）。</summary>
    private async Task PersistAsync()
    {
        try
        {
            await _saveGate.WaitAsync();
            try
            {
                await _store.SaveAsync(_settings);
            }
            finally
            {
                _saveGate.Release();
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Tokenmetry] 时间预设持久化失败（UI 已生效，待下次更改重试）：{ex.Message}");
        }
    }
}
