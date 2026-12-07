using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Tokenmetry.App.ViewModels;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Sync;

namespace Tokenmetry.App.Services;

/// <summary>
/// 应用设置同步的 key 表（settings-sync 设计 §3，唯一出处）：哪些字段过线、如何编码。
/// 纯偏好才进表——设备级设置（自启/关窗/刷新/日志/调试/同步凭据）与计价语义（模型目录/别名/价格）
/// 永不在这里出现。value 统一 TEXT：字符串原样、页边距 invariant 数字、预设清单 JSON 数组。
/// 未知 key 两端都忽略（前向兼容，不做迁移）。
/// </summary>
public static class SettingsSyncKeys
{
    public const string Theme = "theme";
    public const string ThemePalette = "themePalette";
    public const string Language = "language";
    public const string SharePosterLayout = "sharePosterLayout";
    public const string SharePosterTheme = "sharePosterTheme";
    public const string SharePosterProjectMask = "sharePosterProjectMask";
    public const string SharePosterStyle = "sharePosterStyle";
    public const string SharePosterMargin = "sharePosterMargin";
    public const string SharePosterStyleLayouts = "sharePosterStyleLayouts";
    public const string CustomTimePresets = "customTimePresets";
    public const string PriceCalculatorRatioPresets = "priceCalculatorRatioPresets";

    /// <summary>过线键全集（顺序稳定，便于测试与日志）。</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        Theme,
        ThemePalette,
        Language,
        SharePosterLayout,
        SharePosterTheme,
        SharePosterProjectMask,
        SharePosterStyle,
        SharePosterMargin,
        SharePosterStyleLayouts,
        CustomTimePresets,
        PriceCalculatorRatioPresets,
    ];

    /// <summary>读当前值（null = 该字段本次无值/不可编码，跳过）。</summary>
    public static string? Read(AppSettings settings, string key) => key switch
    {
        Theme => settings.Theme,
        ThemePalette => settings.ThemePalette,
        Language => settings.Language,
        SharePosterLayout => settings.SharePosterLayout,
        SharePosterTheme => settings.SharePosterTheme,
        SharePosterProjectMask => settings.SharePosterProjectMask,
        SharePosterStyle => settings.SharePosterStyle,
        SharePosterMargin => settings.SharePosterMargin.ToString("R", CultureInfo.InvariantCulture),
        SharePosterStyleLayouts => JsonSerializer.Serialize(
            settings.SharePosterStyleLayouts ?? new Dictionary<string, string>(),
            SyncJsonContext.Default.DictionaryStringString),
        CustomTimePresets => JsonSerializer.Serialize(
            settings.CustomTimePresets ?? new List<RelativeRangePresetSetting>(),
            SyncJsonContext.Default.ListRelativeRangePresetSetting),
        PriceCalculatorRatioPresets => JsonSerializer.Serialize(
            settings.PriceCalculatorRatioPresets ?? new List<PriceCalculatorRatioPresetSetting>(),
            SyncJsonContext.Default.ListPriceCalculatorRatioPresetSetting),
        _ => null,
    };

    /// <summary>
    /// 写回一个远端值。编码坏了（非法数字/坏 JSON）如实拒绝、保留本机值；未知 key 返回 false。
    /// 主题/语言等字符串档的未知值仍交给消费处既有回落链；预设清单是唯一的复合值，远端是不可信输入，
    /// 必须按与添加预设相同的封闭词表逐条过滤——否则 null 元素/越界天数会在启动装载时抛 NRE
    /// 或放大物化窗口（审查 #1）。
    /// </summary>
    public static bool TryWrite(AppSettings settings, string key, string value)
    {
        switch (key)
        {
            case Theme:
            case ThemePalette:
            case Language:
            case SharePosterLayout:
            case SharePosterTheme:
            case SharePosterProjectMask:
            case SharePosterStyle:
                if (string.IsNullOrEmpty(value))
                {
                    return false;
                }

                switch (key)
                {
                    case Theme: settings.Theme = value; break;
                    case ThemePalette: settings.ThemePalette = value; break;
                    case Language: settings.Language = value; break;
                    case SharePosterLayout: settings.SharePosterLayout = value; break;
                    case SharePosterTheme: settings.SharePosterTheme = value; break;
                    case SharePosterProjectMask: settings.SharePosterProjectMask = value; break;
                    case SharePosterStyle: settings.SharePosterStyle = value; break;
                }

                return true;

            case SharePosterMargin:
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var margin)
                    || double.IsNaN(margin)
                    || double.IsInfinity(margin))
                {
                    return false;
                }

                settings.SharePosterMargin = Math.Clamp(
                    margin, SharePosterRequest.MinMargin, SharePosterRequest.MaxMargin);
                return true;

            case SharePosterStyleLayouts:
                Dictionary<string, string>? styleLayouts;
                try
                {
                    styleLayouts = JsonSerializer.Deserialize(
                        value, SyncJsonContext.Default.DictionaryStringString);
                }
                catch (JsonException)
                {
                    return false;
                }

                if (styleLayouts is null)
                {
                    return false;
                }

                // 远端是不可信输入：脏样式/版式键逐条丢弃（与 CustomTimePresets 同一防御姿态），
                // 存活条目按样式枚举序归位——Read 侧把整表序列化成 TEXT 做变更比对，乱序会打成假差异。
                var acceptedLayouts = new Dictionary<string, string>();
                foreach (var style in Enum.GetValues<SharePosterStyle>())
                {
                    if (styleLayouts.TryGetValue(SharePosterOptions.KeyOf(style), out var raw)
                        && SharePosterOptions.ParseLayoutOrNull(raw) is { } layout)
                    {
                        acceptedLayouts[SharePosterOptions.KeyOf(style)] = SharePosterOptions.KeyOf(layout);
                    }
                }

                if (acceptedLayouts.Count == 0 && styleLayouts.Count > 0)
                {
                    return false;
                }

                settings.SharePosterStyleLayouts = acceptedLayouts;
                return true;

            case CustomTimePresets:
                List<RelativeRangePresetSetting>? presets;
                try
                {
                    presets = JsonSerializer.Deserialize(
                        value, SyncJsonContext.Default.ListRelativeRangePresetSetting);
                }
                catch (JsonException)
                {
                    return false;
                }

                if (presets is null)
                {
                    return false;
                }

                // 与 TimeRangePresetService.TryAdd 同一封闭词表：Id 前缀 + 已知 Kind + 域内 + 去重 + 上限。
                // 坏条目逐条丢弃（中继只搬运，但消费处（启动装载）不做防御）；整值一条都站不住时
                // 如实拒绝，不拿空清单覆盖本机预设。
                var accepted = new List<RelativeRangePresetSetting>();
                var seen = new HashSet<(RelativeRangeKind Kind, int Offset, int Days)>();
                foreach (var preset in presets)
                {
                    if (preset is null
                        || string.IsNullOrEmpty(preset.Id)
                        || !preset.Id.StartsWith(TimeRangeOption.PresetPrefix, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var kind = preset.Kind switch
                    {
                        nameof(RelativeRangeKind.RollingDays) => RelativeRangeKind.RollingDays,
                        nameof(RelativeRangeKind.SingleDay) => RelativeRangeKind.SingleDay,
                        nameof(RelativeRangeKind.Week) => RelativeRangeKind.Week,
                        nameof(RelativeRangeKind.Month) => RelativeRangeKind.Month,
                        _ => (RelativeRangeKind?)null,
                    };
                    if (kind is not { } parsed)
                    {
                        continue;
                    }

                    var spec = new RelativeRangeSpec(parsed, preset.Offset, preset.Days);
                    if (!spec.IsValid || !seen.Add(spec.DedupKey))
                    {
                        continue;
                    }

                    var name = preset.Name?.Trim();
                    if (string.IsNullOrEmpty(name))
                    {
                        name = null;
                    }
                    else if (name.Length > RelativeRangePresetSetting.MaxNameLength)
                    {
                        name = name[..RelativeRangePresetSetting.MaxNameLength];
                    }

                    accepted.Add(new RelativeRangePresetSetting
                    {
                        Id = preset.Id,
                        Name = name,
                        Kind = parsed.ToString(),
                        Offset = spec.Offset,
                        Days = spec.Days,
                    });
                    if (accepted.Count == TimeRangePresetService.MaxPresets)
                    {
                        break;
                    }
                }

                if (accepted.Count == 0 && presets.Count > 0)
                {
                    return false;
                }

                settings.CustomTimePresets = accepted;
                return true;

            case PriceCalculatorRatioPresets:
                List<PriceCalculatorRatioPresetSetting>? ratioPresets;
                try
                {
                    ratioPresets = JsonSerializer.Deserialize(
                        value, SyncJsonContext.Default.ListPriceCalculatorRatioPresetSetting);
                }
                catch (JsonException)
                {
                    return false;
                }

                if (ratioPresets is null)
                {
                    return false;
                }

                // 与计价器 LoadCustomPresets / ConfirmSavePreset 同一封闭词表：远端是不可信输入。
                // id 必须带自定义前缀（内置 chat/code/doc 不落盘，同名 id 会遮蔽内置项）、去重；
                // 名称 trim 后非空并截到上限；百分比钳到非负；条数封顶。坏条目逐条丢弃，
                // 整值一条都站不住时如实拒绝，不拿空清单覆盖本机预设。
                var acceptedRatios = new List<PriceCalculatorRatioPresetSetting>();
                var seenRatioIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var preset in ratioPresets)
                {
                    if (preset is null
                        || string.IsNullOrEmpty(preset.Id)
                        || !preset.Id.StartsWith(PriceCalculatorRatioPresetSetting.CustomIdPrefix, StringComparison.Ordinal)
                        || !seenRatioIds.Add(preset.Id))
                    {
                        continue;
                    }

                    var name = preset.Name?.Trim();
                    if (string.IsNullOrEmpty(name))
                    {
                        continue;
                    }

                    if (name.Length > PriceCalculatorRatioPresetSetting.MaxNameLength)
                    {
                        name = name[..PriceCalculatorRatioPresetSetting.MaxNameLength];
                    }

                    acceptedRatios.Add(new PriceCalculatorRatioPresetSetting
                    {
                        Id = preset.Id,
                        Name = name,
                        FreshInputPercent = Math.Max(0m, preset.FreshInputPercent),
                        CacheReadPercent = Math.Max(0m, preset.CacheReadPercent),
                        CacheWritePercent = Math.Max(0m, preset.CacheWritePercent),
                        OutputPercent = Math.Max(0m, preset.OutputPercent),
                    });
                    if (acceptedRatios.Count == PriceCalculatorRatioPresetSetting.MaxCount)
                    {
                        break;
                    }
                }

                if (acceptedRatios.Count == 0 && ratioPresets.Count > 0)
                {
                    return false;
                }

                settings.PriceCalculatorRatioPresets = acceptedRatios;
                return true;

            default:
                return false;
        }
    }
}
