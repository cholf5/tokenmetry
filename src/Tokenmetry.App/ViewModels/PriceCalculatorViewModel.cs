using Tokenmetry.Infrastructure.Configuration;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tokenmetry.App.Controls;
using Tokenmetry.App.Localization;
using Tokenmetry.App.Services;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Services;

namespace Tokenmetry.App.ViewModels;

/// <summary>计价器用量输入方式：分项填写（输入 + 命中率 + 缓存写 + 输出）/ 总量 + 配比。</summary>
public enum PriceCalculatorUsageMode
{
    Detail,
    Ratio,
}

/// <summary>
/// 计价器模型下拉选项：包一层目录定义，供 AutoCompleteBox 搜索用；
/// ToString 即选中后输入框里的文本（Avalonia 12 AutoCompleteBox 无 TextBinding，默认走 ToString）。
/// </summary>
public sealed record PriceCalculatorModelOption
{
    public required ModelDefinition Definition { get; init; }

    public string Id => Definition.Id;

    public string DisplayLabel => Definition.DisplayLabel;

    public string Vendor => Definition.Vendor;

    public bool HasPrice => Definition.HasPrice;

    /// <summary>下拉行的厂商头像视觉（官方 logo / 字母 / 色块 / 上传图，与统计页同源同机制）。</summary>
    public ModelAvatarVisual Avatar => ModelAvatarVisual.FromDefinition(Definition, DisplayLabel);

    public override string ToString() => DisplayLabel;
}

/// <summary>
/// 配比预设：内置三组（名称随语言走、不入库）+ 用户自定义组（名称原样存 settings.json）。
/// </summary>
/// <param name="Id">稳定 id；自定义以 <c>custom-</c> 开头。</param>
/// <param name="Name">展示名。</param>
/// <param name="IsBuiltIn">内置组不可删除；同名保存只覆盖自定义组。</param>
/// <param name="FreshInputPercent">输入（未命中）占比。</param>
/// <param name="CacheReadPercent">缓存读占比。</param>
/// <param name="CacheWritePercent">缓存写占比。</param>
/// <param name="OutputPercent">输出占比。</param>
public sealed record PriceCalculatorPresetOption(
    string Id,
    string Name,
    bool IsBuiltIn,
    decimal FreshInputPercent,
    decimal CacheReadPercent,
    decimal CacheWritePercent,
    decimal OutputPercent);

/// <summary>
/// 模型计价器（I-CALC 独立工具）VM：选模型 + 填用量 → 实时出费用。与统计零关系——
/// 模型与价格只读自共享模型目录（<see cref="ModelCatalog"/>，快照 + 远程 + 用户覆盖三层），
/// 计算走 <see cref="ModelCostCalculator"/>（与主管道同一计价公式），不触碰 facts 存储。
/// <para><b>四桶统一</b>：4 个单价 ↔ 4 个 token 桶 ↔ 4 行账单（未命中输入 / 缓存读 / 缓存写 /
/// 输出），颜色一一对应。用量有两种视角：分项（输入总量 × 命中率 + 缓存写 + 输出，精确）与
/// 总量配比（总 tokens × 四个百分比权重，按占比归一，估算）；切换保留两套数值，互不覆盖。</para>
/// <para><b>持久化</b>：模式、当前配比、自定义预设、上次预设写 <see cref="AppSettings"/>
/// （不存瞬时 token 数）。配比编辑 500ms 防抖落盘，模式/预设变更立即落盘。</para>
/// <para>语言切换：静态文案由 Translations 绑定自译，本 VM 的计算串（明细/提示/预设名）在
/// PropertyChanged(CurrentLanguage) 时整体重算；订阅经 <see cref="Detach"/> 解除——
/// 计价器窗口关窗即弃、重开重建，窗口 Closed 由 <see cref="PriceCalculatorLauncher"/> 接线调用。</para>
/// </summary>
public sealed partial class PriceCalculatorViewModel : ObservableObject
{
    /// <summary>下拉候选上限：全量目录在远程刷新后可达千级，过滤结果封顶保住下拉渲染。</summary>
    private const int MaxOptions = 300;

    /// <summary>自定义预设上限（超出的按最早保存的淘汰，避免 settings.json 无限膨胀）。</summary>
    private const int MaxCustomPresets = PriceCalculatorRatioPresetSetting.MaxCount;

    private const string ModeDetail = "detail";
    private const string ModeRatio = "ratio";
    private const string CustomPresetIdPrefix = PriceCalculatorRatioPresetSetting.CustomIdPrefix;
    private const string EmptyValue = "—";

    private readonly ModelCatalog _catalog;
    private readonly AppSettings _settings;
    private readonly IAppSettingsStore? _settingsStore;
    private readonly List<PriceCalculatorPresetOption> _customPresets = new();

    /// <summary>加载 / 批量套用预设时抑制「编辑配比 → 清空预设选中 / 落盘」的副作用。</summary>
    private bool _suppressPresetEvents;

    private bool _loading = true;
    private int _persistGeneration;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private PriceCalculatorModelOption? _selectedModel;

    // ── 分项用量 ──
    [ObservableProperty]
    private string _inputTokensText = string.Empty;

    [ObservableProperty]
    private string _cacheHitRateText = string.Empty;

    [ObservableProperty]
    private string _cacheWriteTokensText = string.Empty;

    [ObservableProperty]
    private string _outputTokensText = string.Empty;

    // ── 手动单价（同一张单价卡的变形）──
    [ObservableProperty]
    private bool _manualPrices;

    [ObservableProperty]
    private string _manualInputPriceText = string.Empty;

    [ObservableProperty]
    private string _manualCacheReadPriceText = string.Empty;

    [ObservableProperty]
    private string _manualCacheWritePriceText = string.Empty;

    [ObservableProperty]
    private string _manualOutputPriceText = string.Empty;

    // ── 用量模式 ──
    [ObservableProperty]
    private PriceCalculatorUsageMode _usageMode = PriceCalculatorUsageMode.Detail;

    // ── 配比用量 ──
    [ObservableProperty]
    private string _totalTokensText = string.Empty;

    [ObservableProperty]
    private string _ratioInputText = string.Empty;

    [ObservableProperty]
    private string _ratioCacheReadText = string.Empty;

    [ObservableProperty]
    private string _ratioCacheWriteText = string.Empty;

    [ObservableProperty]
    private string _ratioOutputText = string.Empty;

    // ── 单价展示（自动读目录 / 手动回显）──
    [ObservableProperty]
    private string _inputPriceText = EmptyValue;

    [ObservableProperty]
    private string _cacheReadPriceText = EmptyValue;

    [ObservableProperty]
    private string _cacheWritePriceText = EmptyValue;

    [ObservableProperty]
    private string _outputPriceText = EmptyValue;

    // ── 字段级校验（红边 + 行内错误；与全局 HintText 并存，后者只兜底）──
    [ObservableProperty]
    private bool _inputTokensInvalid;

    [ObservableProperty]
    private bool _cacheHitRateInvalid;

    [ObservableProperty]
    private bool _cacheWriteTokensInvalid;

    [ObservableProperty]
    private bool _outputTokensInvalid;

    [ObservableProperty]
    private bool _manualInputPriceInvalid;

    [ObservableProperty]
    private bool _manualCacheReadPriceInvalid;

    [ObservableProperty]
    private bool _manualCacheWritePriceInvalid;

    [ObservableProperty]
    private bool _manualOutputPriceInvalid;

    [ObservableProperty]
    private bool _totalTokensInvalid;

    [ObservableProperty]
    private bool _ratioInputInvalid;

    [ObservableProperty]
    private bool _ratioCacheReadInvalid;

    [ObservableProperty]
    private bool _ratioCacheWriteInvalid;

    [ObservableProperty]
    private bool _ratioOutputInvalid;

    // ── 分项辅助展示 ──
    [ObservableProperty]
    private string _hitSplitText = string.Empty;

    // ── 配比辅助展示 ──
    [ObservableProperty]
    private string _ratioInputTokensText = string.Empty;

    [ObservableProperty]
    private string _ratioCacheReadTokensText = string.Empty;

    [ObservableProperty]
    private string _ratioCacheWriteTokensText = string.Empty;

    [ObservableProperty]
    private string _ratioOutputTokensText = string.Empty;

    [ObservableProperty]
    private string _ratioSumText = "0%";

    [ObservableProperty]
    private bool _isRatioNormalized;

    [ObservableProperty]
    private bool _canFillRatio;

    [ObservableProperty]
    private IReadOnlyList<double> _ratioShares = Array.Empty<double>();

    // ── 结果（账单卡）──
    [ObservableProperty]
    private bool _hasResult;

    [ObservableProperty]
    private string _freshInputDetailText = string.Empty;

    [ObservableProperty]
    private string _cacheReadDetailText = string.Empty;

    [ObservableProperty]
    private string _cacheWriteDetailText = string.Empty;

    [ObservableProperty]
    private string _outputDetailText = string.Empty;

    [ObservableProperty]
    private string _freshInputCostText = string.Empty;

    [ObservableProperty]
    private string _cacheReadCostText = string.Empty;

    [ObservableProperty]
    private string _cacheWriteCostText = string.Empty;

    [ObservableProperty]
    private string _outputCostText = string.Empty;

    [ObservableProperty]
    private string _freshInputShareText = string.Empty;

    [ObservableProperty]
    private string _cacheReadShareText = string.Empty;

    [ObservableProperty]
    private string _cacheWriteShareText = string.Empty;

    [ObservableProperty]
    private string _outputShareText = string.Empty;

    [ObservableProperty]
    private string _totalCostText = string.Empty;

    [ObservableProperty]
    private string _blendedCostText = string.Empty;

    [ObservableProperty]
    private string _receiptTokensText = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<double> _costShares = Array.Empty<double>();

    [ObservableProperty]
    private string _hintText = string.Empty;

    // ── 预设编辑 ──
    [ObservableProperty]
    private PriceCalculatorPresetOption? _selectedPreset;

    [ObservableProperty]
    private bool _isSavePresetOpen;

    [ObservableProperty]
    private string _presetNameText = string.Empty;

    [ObservableProperty]
    private string _presetStatusText = string.Empty;

    // ── 复制反馈 ──
    [ObservableProperty]
    private bool _isCopied;

    public PriceCalculatorViewModel(
        ModelCatalog catalog,
        AppSettings? settings = null,
        IAppSettingsStore? settingsStore = null)
    {
        _catalog = catalog;
        _settings = settings ?? new AppSettings();
        _settingsStore = settingsStore;

        // 有价的排前面（搜"便宜的"场景别让无价条目占满下拉），组内按 ID 序数稳定排序。
        ModelOptions = catalog.Definitions
            .Select(definition => new PriceCalculatorModelOption { Definition = definition })
            .OrderByDescending(option => option.HasPrice)
            .ThenBy(option => option.Id, StringComparer.Ordinal)
            .ToArray();

        _usageMode = ParseMode(_settings.PriceCalculatorUsageMode);
        LoadCustomPresets();
        RebuildPresets();
        LoadRatioPreferences();

        Translations.Instance.PropertyChanged += OnTranslationsPropertyChanged;
        _loading = false;
        Recompute();
    }

    /// <summary>全量模型选项（只读快照；开窗时取一次，远程刷新不回流已开窗口——重开即见新表）。</summary>
    public IReadOnlyList<PriceCalculatorModelOption> ModelOptions { get; }

    /// <summary>配比预选项（内置三组 + 用户自定义；语言切换时重建以刷新内置名称）。</summary>
    public ObservableCollection<PriceCalculatorPresetOption> Presets { get; } = new();

    /// <summary>搜索过滤后的下拉候选（按 ID / 显示名 / 厂商包含匹配，封顶 <see cref="MaxOptions"/>）。</summary>
    public IReadOnlyList<PriceCalculatorModelOption> FilteredModelOptions
    {
        get
        {
            if (string.IsNullOrWhiteSpace(SearchText))
            {
                return ModelOptions.Take(MaxOptions).ToArray();
            }

            return ModelOptions
                .Where(option => Matches(option, SearchText))
                .Take(MaxOptions)
                .ToArray();
        }
    }

    public bool IsDetailMode
    {
        get => UsageMode == PriceCalculatorUsageMode.Detail;
        set
        {
            if (value)
            {
                UsageMode = PriceCalculatorUsageMode.Detail;
            }
        }
    }

    public bool IsRatioMode
    {
        get => UsageMode == PriceCalculatorUsageMode.Ratio;
        set
        {
            if (value)
            {
                UsageMode = PriceCalculatorUsageMode.Ratio;
            }
        }
    }

    public bool HasHint => HintText.Length > 0;

    public bool HasPresetStatus => PresetStatusText.Length > 0;

    public bool CanDeletePreset => SelectedPreset is { IsBuiltIn: false };

    public string CopyActionText => IsCopied
        ? Translations.Instance.PriceCalculatorCopied
        : Translations.Instance.PriceCalculatorCopy;

    /// <summary>解除 Translations 订阅（窗口 Closed 时调用；否则 VM 沿事件钉死在进程里）。</summary>
    public void Detach()
    {
        Translations.Instance.PropertyChanged -= OnTranslationsPropertyChanged;
        PersistPreferences(immediate: true);
    }

    /// <summary>
    /// 设置同步拉回配比预设后热应用（UI 线程）：重读设置里的自定义清单并重建下拉。
    /// 保留当前配比输入与仍存在的选中项；窗口开着时若不清掉旧清单，下一次保存会把同步来的预设覆盖掉。
    /// </summary>
    public void ReloadSyncedPresets()
    {
        LoadCustomPresets();
        RebuildPresets();
    }

    /// <summary>复制按钮的纯文本估算（剪贴板写入在窗口代码里，VM 不依赖显示平台）。</summary>
    public string BuildCopyText()
    {
        if (!HasResult)
        {
            return string.Empty;
        }

        var t = Translations.Instance;
        var builder = new StringBuilder();
        builder.AppendLine(t.PriceCalculatorTitle);
        AppendCopyRow(builder, t.PriceCalculatorFreshInput, FreshInputDetailText, FreshInputCostText);
        AppendCopyRow(builder, t.PriceCalculatorCacheRead, CacheReadDetailText, CacheReadCostText);
        AppendCopyRow(builder, t.PriceCalculatorCacheWrite, CacheWriteDetailText, CacheWriteCostText);
        AppendCopyRow(builder, t.PriceCalculatorOutput, OutputDetailText, OutputCostText);
        builder.AppendLine($"{t.PriceCalculatorTotal}: {TotalCostText}");
        builder.Append($"{t.PriceCalculatorBlended}: {BlendedCostText}");
        return builder.ToString();
    }

    private static void AppendCopyRow(StringBuilder builder, string name, string detail, string cost)
    {
        builder.AppendLine($"{name}: {detail} = {cost}");
    }

    /// <summary>复制成功后由窗口调用；1.2s 后窗口再把它复位。</summary>
    public void MarkCopied() => IsCopied = true;

    partial void OnHintTextChanged(string value) => OnPropertyChanged(nameof(HasHint));

    partial void OnPresetStatusTextChanged(string value) => OnPropertyChanged(nameof(HasPresetStatus));

    partial void OnIsCopiedChanged(bool value) => OnPropertyChanged(nameof(CopyActionText));

    partial void OnSearchTextChanged(string value) => OnPropertyChanged(nameof(FilteredModelOptions));

    partial void OnSelectedModelChanged(PriceCalculatorModelOption? value)
    {
        // 无价模型选中即自动进手动填价（用户可再取消勾选）。
        if (value is { } selected && !selected.HasPrice && !ManualPrices)
        {
            ManualPrices = true;
            return; // ManualPrices 变更会触发 Recompute
        }

        Recompute();
    }

    partial void OnInputTokensTextChanged(string value) => Recompute();

    partial void OnCacheHitRateTextChanged(string value) => Recompute();

    partial void OnCacheWriteTokensTextChanged(string value) => Recompute();

    partial void OnOutputTokensTextChanged(string value) => Recompute();

    partial void OnManualPricesChanged(bool value) => Recompute();

    partial void OnManualInputPriceTextChanged(string value) => Recompute();

    partial void OnManualCacheReadPriceTextChanged(string value) => Recompute();

    partial void OnManualCacheWritePriceTextChanged(string value) => Recompute();

    partial void OnManualOutputPriceTextChanged(string value) => Recompute();

    partial void OnUsageModeChanged(PriceCalculatorUsageMode value)
    {
        OnPropertyChanged(nameof(IsDetailMode));
        OnPropertyChanged(nameof(IsRatioMode));
        Recompute();
        PersistPreferences(immediate: true);
    }

    partial void OnTotalTokensTextChanged(string value) => Recompute();

    partial void OnRatioInputTextChanged(string value) => OnRatioFieldChanged();

    partial void OnRatioCacheReadTextChanged(string value) => OnRatioFieldChanged();

    partial void OnRatioCacheWriteTextChanged(string value) => OnRatioFieldChanged();

    partial void OnRatioOutputTextChanged(string value) => OnRatioFieldChanged();

    partial void OnSelectedPresetChanged(PriceCalculatorPresetOption? value)
    {
        OnPropertyChanged(nameof(CanDeletePreset));
        if (_suppressPresetEvents)
        {
            return;
        }

        if (value is not null)
        {
            ApplyPreset(value);
        }

        PersistPreferences(immediate: true);
    }

    [RelayCommand]
    private void BeginSavePreset()
    {
        PresetNameText = string.Empty;
        PresetStatusText = string.Empty;
        IsSavePresetOpen = true;
    }

    [RelayCommand]
    private void CancelSavePreset()
    {
        IsSavePresetOpen = false;
        PresetNameText = string.Empty;
    }

    [RelayCommand]
    private void ConfirmSavePreset()
    {
        var name = PresetNameText.Trim();
        if (name.Length == 0 || !TryReadRatioWeights(out var fresh, out var cacheRead, out var cacheWrite, out var output))
        {
            return;
        }

        if (name.Length > PriceCalculatorRatioPresetSetting.MaxNameLength)
        {
            name = name[..PriceCalculatorRatioPresetSetting.MaxNameLength];
        }

        var existing = _customPresets.FirstOrDefault(
            preset => string.Equals(preset.Name, name, StringComparison.OrdinalIgnoreCase));
        var overwritten = existing is not null;
        var id = existing?.Id ?? CustomPresetIdPrefix + Guid.NewGuid().ToString("N");
        var option = new PriceCalculatorPresetOption(id, name, IsBuiltIn: false, fresh, cacheRead, cacheWrite, output);

        if (existing is not null)
        {
            var index = _customPresets.FindIndex(preset => preset.Id == existing.Id);
            _customPresets[index] = option;
        }
        else
        {
            if (_customPresets.Count >= MaxCustomPresets)
            {
                _customPresets.RemoveAt(0);
            }

            _customPresets.Add(option);
        }

        RebuildPresets();
        SelectPresetById(id);
        IsSavePresetOpen = false;
        PresetNameText = string.Empty;
        PresetStatusText = overwritten
            ? Translations.Instance.PriceCalculatorPresetOverwritten
            : Translations.Instance.PriceCalculatorPresetSaved;
        PersistPreferences(immediate: true);
    }

    [RelayCommand]
    private void DeletePreset()
    {
        if (SelectedPreset is not { IsBuiltIn: false } preset)
        {
            return;
        }

        _customPresets.RemoveAll(candidate => candidate.Id == preset.Id);
        RebuildPresets();
        PresetStatusText = string.Empty;
        PersistPreferences(immediate: true);
    }

    [RelayCommand]
    private void FillRatioTo100()
    {
        if (!TryReadRatioWeights(out var fresh, out var cacheRead, out var cacheWrite, out var output))
        {
            return;
        }

        var sum = fresh + cacheRead + cacheWrite + output;
        decimal[] target;
        if (sum <= 0m)
        {
            target = [25m, 55m, 5m, 15m];
        }
        else
        {
            target =
            [
                RoundPercent(fresh / sum * 100m),
                RoundPercent(cacheRead / sum * 100m),
                RoundPercent(cacheWrite / sum * 100m),
                RoundPercent(output / sum * 100m),
            ];
            // 四舍五入到 0.1 后可能差 0.1：把差额补到第一桶，保证合计恰为 100。
            target[0] = RoundPercent(target[0] + (100m - (target[0] + target[1] + target[2] + target[3])));
        }

        SetRatioTexts(target[0], target[1], target[2], target[3]);
        OnRatioFieldChanged();
    }

    [RelayCommand]
    private void ApplyTotalChip(string? amount)
    {
        if (!string.IsNullOrEmpty(amount))
        {
            TotalTokensText = amount;
        }
    }

    private static decimal RoundPercent(decimal value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);

    private static bool Matches(PriceCalculatorModelOption option, string search)
    {
        return option.Id.Contains(search, StringComparison.OrdinalIgnoreCase)
            || (option.DisplayLabel.Contains(search, StringComparison.OrdinalIgnoreCase) && !string.Equals(option.DisplayLabel, option.Id, StringComparison.Ordinal))
            || option.Vendor.Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    private void OnTranslationsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Translations.CurrentLanguage))
        {
            RebuildPresets();
            OnPropertyChanged(nameof(CopyActionText));
            Recompute();
        }
    }

    /// <summary>用户改了配比百分比：与预设不再一致 → 清空下拉选中，重算并防抖落盘。</summary>
    private void OnRatioFieldChanged()
    {
        if (_suppressPresetEvents)
        {
            return;
        }

        // 用户改了配比数值：与任何预设都不再一致，下拉回到「未选」，保存时按新名字存。
        if (SelectedPreset is not null)
        {
            _suppressPresetEvents = true;
            SelectedPreset = null;
            _suppressPresetEvents = false;
            OnPropertyChanged(nameof(CanDeletePreset));
        }

        Recompute();
        PersistPreferences();
    }

    /// <summary>整体重算：解析当前模式 → 取价格条目 → 四桶估算 → 回写账单；另一模式的字段不参与。</summary>
    private void Recompute()
    {
        var hasError = false;
        string hint = string.Empty;

        // 1) 价格：手动态看四个手填价，自动态读目录；无价模型给提示、结果区回落空状态。
        ModelPriceEntry? entry = null;
        string? modelId = null;
        ResetManualPriceErrors();
        ResetPriceTexts();
        if (ManualPrices)
        {
            entry = BuildManualEntry();
            hasError |= ManualInputPriceInvalid || ManualCacheReadPriceInvalid
                || ManualCacheWritePriceInvalid || ManualOutputPriceInvalid;
        }
        else if (SelectedModel is { } selected)
        {
            if (selected.HasPrice)
            {
                entry = selected.Definition.ToPriceEntry(includeMatchPattern: false);
                modelId = selected.Id;
                if (entry is not null)
                {
                    InputPriceText = UsdCostFormatter.FormatPerMillion(entry.InputPerMillion);
                    CacheReadPriceText = UsdCostFormatter.FormatPerMillion(entry.CacheReadPerMillion);
                    CacheWritePriceText = UsdCostFormatter.FormatPerMillion(entry.CacheWritePerMillion);
                    OutputPriceText = UsdCostFormatter.FormatPerMillion(entry.OutputPerMillion);
                }
            }
            else
            {
                hint = Translations.Instance.PriceCalculatorNoPriceHint;
            }
        }

        // 2) 用量：只解析当前模式，避免隐藏字段的脏值暂停可见结果。
        var detailMode = UsageMode == PriceCalculatorUsageMode.Detail;
        if (detailMode)
        {
            ClearRatioErrors();
            hasError |= ParseDetailUsage(entry, modelId);
        }
        else
        {
            ClearDetailErrors();
            hasError |= ParseRatioUsage(entry, modelId);
        }

        if (hasError)
        {
            hint = Translations.Instance.PriceCalculatorInvalidNumber;
            ResetResult();
        }
        else if (entry is null)
        {
            ResetResult();
        }

        HintText = hint;
    }

    private bool ParseDetailUsage(ModelPriceEntry? entry, string? modelId)
    {
        var input = ParseTokens(InputTokensText, out var inputOk);
        InputTokensInvalid = !inputOk;
        var rateOk = TokenAmountTextParser.TryParsePercent(CacheHitRateText, out var hitRate);
        CacheHitRateInvalid = !rateOk;
        var cacheWrite = ParseTokens(CacheWriteTokensText, out var cacheWriteOk);
        CacheWriteTokensInvalid = !cacheWriteOk;
        var output = ParseTokens(OutputTokensText, out var outputOk);
        OutputTokensInvalid = !outputOk;

        if (inputOk && rateOk)
        {
            var cacheRead = ModelCostCalculator.SplitCacheRead(input, hitRate);
            HitSplitText = string.Format(
                Translations.Instance.PriceCalculatorHitSplitFormat,
                TrendChart.FormatCompactTokens(cacheRead),
                TrendChart.FormatCompactTokens(Math.Max(0, input - cacheRead)));
        }
        else
        {
            HitSplitText = string.Empty;
        }

        if (!inputOk || !rateOk || !cacheWriteOk || !outputOk)
        {
            return true;
        }

        if (entry is null)
        {
            return false;
        }

        var estimate = ModelCostCalculator.Calculate(entry, input, hitRate, cacheWrite, output, modelId);
        ApplyEstimate(estimate, entry);
        return false;
    }

    private bool ParseRatioUsage(ModelPriceEntry? entry, string? modelId)
    {
        var total = ParseTokens(TotalTokensText, out var totalOk);
        TotalTokensInvalid = !totalOk;
        var freshOk = TokenAmountTextParser.TryParseRatioPercent(RatioInputText, out var fresh);
        RatioInputInvalid = !freshOk;
        var cacheReadOk = TokenAmountTextParser.TryParseRatioPercent(RatioCacheReadText, out var cacheRead);
        RatioCacheReadInvalid = !cacheReadOk;
        var cacheWriteOk = TokenAmountTextParser.TryParseRatioPercent(RatioCacheWriteText, out var cacheWrite);
        RatioCacheWriteInvalid = !cacheWriteOk;
        var outputOk = TokenAmountTextParser.TryParseRatioPercent(RatioOutputText, out var output);
        RatioOutputInvalid = !outputOk;

        var sum = fresh + cacheRead + cacheWrite + output;
        RatioSumText = FormatPercent(sum);
        IsRatioNormalized = sum > 0m && Math.Abs(sum - 100m) > 0.001m;
        CanFillRatio = Math.Abs(sum - 100m) > 0.001m;

        var split = sum > 0m
            ? ModelCostCalculator.SplitByRatio(total, fresh, cacheRead, cacheWrite, output)
            : default;
        RatioInputTokensText = TrendChart.FormatCompactTokens(split.FreshInputTokens);
        RatioCacheReadTokensText = TrendChart.FormatCompactTokens(split.CacheReadTokens);
        RatioCacheWriteTokensText = TrendChart.FormatCompactTokens(split.CacheWriteTokens);
        RatioOutputTokensText = TrendChart.FormatCompactTokens(split.OutputTokens);
        RatioShares = sum > 0m
            ? new[] { (double)(fresh / sum), (double)(cacheRead / sum), (double)(cacheWrite / sum), (double)(output / sum) }
            : new[] { 0d, 0d, 0d, 0d };

        if (!totalOk || !freshOk || !cacheReadOk || !cacheWriteOk || !outputOk)
        {
            return true;
        }

        if (entry is null)
        {
            return false;
        }

        var estimate = ModelCostCalculator.CalculateBuckets(
            entry,
            split.FreshInputTokens,
            split.CacheReadTokens,
            split.CacheWriteTokens,
            split.OutputTokens,
            modelId);
        ApplyEstimate(estimate, entry);
        return false;
    }

    private void ApplyEstimate(ModelCostEstimate estimate, ModelPriceEntry entry)
    {
        FreshInputDetailText = DetailText(estimate.FreshInputTokens, entry.InputPerMillion);
        CacheReadDetailText = DetailText(estimate.CacheReadTokens, entry.CacheReadPerMillion);
        CacheWriteDetailText = DetailText(estimate.CacheWriteTokens, entry.CacheWritePerMillion);
        OutputDetailText = DetailText(estimate.OutputTokens, entry.OutputPerMillion);
        FreshInputCostText = UsdCostFormatter.Format(estimate.FreshInputCostUsd);
        CacheReadCostText = UsdCostFormatter.Format(estimate.CacheReadCostUsd);
        CacheWriteCostText = UsdCostFormatter.Format(estimate.CacheWriteCostUsd);
        OutputCostText = UsdCostFormatter.Format(estimate.OutputCostUsd);
        FreshInputShareText = ShareText(estimate.FreshInputCostUsd, estimate.TotalCostUsd);
        CacheReadShareText = ShareText(estimate.CacheReadCostUsd, estimate.TotalCostUsd);
        CacheWriteShareText = ShareText(estimate.CacheWriteCostUsd, estimate.TotalCostUsd);
        OutputShareText = ShareText(estimate.OutputCostUsd, estimate.TotalCostUsd);
        TotalCostText = UsdCostFormatter.Format(estimate.TotalCostUsd);
        BlendedCostText = UsdCostFormatter.FormatPerMillion(estimate.BlendedPerMillionUsd);
        ReceiptTokensText = string.Format(
            Translations.Instance.PriceCalculatorTotalTokensFormat,
            TrendChart.FormatCompactTokens(estimate.TotalTokens));
        CostShares = ShareFractions(
            estimate.FreshInputCostUsd,
            estimate.CacheReadCostUsd,
            estimate.CacheWriteCostUsd,
            estimate.OutputCostUsd);
        HasResult = true;
    }

    private void ResetResult()
    {
        HasResult = false;
        FreshInputDetailText = string.Empty;
        CacheReadDetailText = string.Empty;
        CacheWriteDetailText = string.Empty;
        OutputDetailText = string.Empty;
        FreshInputCostText = string.Empty;
        CacheReadCostText = string.Empty;
        CacheWriteCostText = string.Empty;
        OutputCostText = string.Empty;
        FreshInputShareText = string.Empty;
        CacheReadShareText = string.Empty;
        CacheWriteShareText = string.Empty;
        OutputShareText = string.Empty;
        TotalCostText = string.Empty;
        BlendedCostText = string.Empty;
        ReceiptTokensText = string.Empty;
        CostShares = Array.Empty<double>();
    }

    /// <summary>
    /// 手动填价条目：输入 / 输出必填；缓存读可空 → 输入价 × 0.1（快照解析同规则）；
    /// 缓存写可空 → 输入价 × 1.25（<see cref="ModelPriceEntry.DefaultCacheWriteMultiplier"/>）。
    /// 同时把已填的有效值回显到单价卡（填一半也能看到自己填的价）。
    /// </summary>
    private ModelPriceEntry? BuildManualEntry()
    {
        var inputFilled = ManualInputPriceText.Trim().Length > 0;
        var outputFilled = ManualOutputPriceText.Trim().Length > 0;
        var cacheReadFilled = ManualCacheReadPriceText.Trim().Length > 0;
        var cacheWriteFilled = ManualCacheWritePriceText.Trim().Length > 0;

        var inputOk = !inputFilled || TokenAmountTextParser.TryParsePrice(ManualInputPriceText, out _);
        var outputOk = !outputFilled || TokenAmountTextParser.TryParsePrice(ManualOutputPriceText, out _);
        var cacheReadOk = !cacheReadFilled || TokenAmountTextParser.TryParsePrice(ManualCacheReadPriceText, out _);
        var cacheWriteOk = !cacheWriteFilled || TokenAmountTextParser.TryParsePrice(ManualCacheWritePriceText, out _);
        ManualInputPriceInvalid = inputFilled && !inputOk;
        ManualOutputPriceInvalid = outputFilled && !outputOk;
        ManualCacheReadPriceInvalid = cacheReadFilled && !cacheReadOk;
        ManualCacheWritePriceInvalid = cacheWriteFilled && !cacheWriteOk;

        TokenAmountTextParser.TryParsePrice(ManualInputPriceText, out var inputPrice);
        TokenAmountTextParser.TryParsePrice(ManualOutputPriceText, out var outputPrice);
        TokenAmountTextParser.TryParsePrice(ManualCacheReadPriceText, out var cacheReadPrice);
        TokenAmountTextParser.TryParsePrice(ManualCacheWritePriceText, out var cacheWritePrice);
        var inputUsable = inputFilled && inputOk;

        InputPriceText = inputUsable ? UsdCostFormatter.FormatPerMillion(inputPrice) : EmptyValue;
        CacheReadPriceText = cacheReadFilled && cacheReadOk
            ? UsdCostFormatter.FormatPerMillion(cacheReadPrice)
            : inputUsable
                ? UsdCostFormatter.FormatPerMillion(inputPrice * ModelPriceEntry.DefaultCacheReadMultiplier)
                : EmptyValue;
        CacheWritePriceText = cacheWriteFilled && cacheWriteOk
            ? UsdCostFormatter.FormatPerMillion(cacheWritePrice)
            : inputUsable
                ? UsdCostFormatter.FormatPerMillion(inputPrice * ModelPriceEntry.DefaultCacheWriteMultiplier)
                : EmptyValue;
        OutputPriceText = outputFilled && outputOk
            ? UsdCostFormatter.FormatPerMillion(outputPrice)
            : EmptyValue;

        if (!inputOk || !outputOk || !cacheReadOk || !cacheWriteOk || !inputFilled || !outputFilled)
        {
            return null;
        }

        return new ModelPriceEntry
        {
            ModelId = "manual",
            Provider = string.Empty,
            InputPerMillion = inputPrice,
            OutputPerMillion = outputPrice,
            CacheReadPerMillion = cacheReadFilled
                ? cacheReadPrice
                : inputPrice * ModelPriceEntry.DefaultCacheReadMultiplier,
            CacheWritePerMillion = cacheWriteFilled
                ? cacheWritePrice
                : inputPrice * ModelPriceEntry.DefaultCacheWriteMultiplier,
        };
    }

    private void ResetManualPriceErrors()
    {
        ManualInputPriceInvalid = false;
        ManualOutputPriceInvalid = false;
        ManualCacheReadPriceInvalid = false;
        ManualCacheWritePriceInvalid = false;
    }

    private void ResetPriceTexts()
    {
        InputPriceText = EmptyValue;
        CacheReadPriceText = EmptyValue;
        CacheWritePriceText = EmptyValue;
        OutputPriceText = EmptyValue;
    }

    private void ClearDetailErrors()
    {
        InputTokensInvalid = false;
        CacheHitRateInvalid = false;
        CacheWriteTokensInvalid = false;
        OutputTokensInvalid = false;
    }

    private void ClearRatioErrors()
    {
        TotalTokensInvalid = false;
        RatioInputInvalid = false;
        RatioCacheReadInvalid = false;
        RatioCacheWriteInvalid = false;
        RatioOutputInvalid = false;
    }

    private static long ParseTokens(string text, out bool ok)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            ok = true;
            return 0;
        }

        ok = TokenAmountTextParser.TryParseTokens(text, out var tokens);
        return ok ? tokens : 0;
    }

    /// <summary>明细行：tokens × 单价；成本为零时仍显示单价，便于核对（0 × $3 也是有效信息）。</summary>
    private static string DetailText(long tokens, decimal perMillion)
    {
        return $"{tokens.ToString("N0", CultureInfo.CurrentCulture)} × {UsdCostFormatter.FormatPerMillion(perMillion)}";
    }

    private static string ShareText(decimal cost, decimal totalCost)
    {
        return totalCost > 0m
            ? (cost / totalCost * 100m).ToString("0.#", CultureInfo.CurrentCulture) + "%"
            : "0%";
    }

    private static IReadOnlyList<double> ShareFractions(decimal a, decimal b, decimal c, decimal d)
    {
        var total = a + b + c + d;
        if (total <= 0m)
        {
            return new[] { 0d, 0d, 0d, 0d };
        }

        return new[]
        {
            (double)(a / total),
            (double)(b / total),
            (double)(c / total),
            (double)(d / total),
        };
    }

    private static string FormatPercent(decimal percent)
    {
        return percent.ToString("0.#", CultureInfo.CurrentCulture) + "%";
    }

    private void ApplyPreset(PriceCalculatorPresetOption preset)
    {
        _suppressPresetEvents = true;
        SetRatioTexts(preset.FreshInputPercent, preset.CacheReadPercent, preset.CacheWritePercent, preset.OutputPercent);
        _suppressPresetEvents = false;
        PresetStatusText = string.Empty;
        Recompute();
    }

    private void SetRatioTexts(decimal fresh, decimal cacheRead, decimal cacheWrite, decimal output)
    {
        var wasSuppressed = _suppressPresetEvents;
        _suppressPresetEvents = true;
        RatioInputText = FormatPercentInput(fresh);
        RatioCacheReadText = FormatPercentInput(cacheRead);
        RatioCacheWriteText = FormatPercentInput(cacheWrite);
        RatioOutputText = FormatPercentInput(output);
        _suppressPresetEvents = wasSuppressed;
    }

    private static string FormatPercentInput(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private bool TryReadRatioWeights(out decimal fresh, out decimal cacheRead, out decimal cacheWrite, out decimal output)
    {
        fresh = 0m;
        cacheRead = 0m;
        cacheWrite = 0m;
        output = 0m;
        return TokenAmountTextParser.TryParseRatioPercent(RatioInputText, out fresh)
               && TokenAmountTextParser.TryParseRatioPercent(RatioCacheReadText, out cacheRead)
               && TokenAmountTextParser.TryParseRatioPercent(RatioCacheWriteText, out cacheWrite)
               && TokenAmountTextParser.TryParseRatioPercent(RatioOutputText, out output);
    }

    // ── 预设集合 ──

    private void RebuildPresets()
    {
        var selectedId = SelectedPreset?.Id;
        _suppressPresetEvents = true;
        Presets.Clear();
        foreach (var preset in BuiltInPresets())
        {
            Presets.Add(preset);
        }

        foreach (var preset in _customPresets)
        {
            Presets.Add(preset);
        }

        SelectedPreset = selectedId is null
            ? null
            : Presets.FirstOrDefault(preset => preset.Id == selectedId);
        _suppressPresetEvents = false;
        OnPropertyChanged(nameof(CanDeletePreset));
    }

    private void SelectPresetById(string id)
    {
        var preset = Presets.FirstOrDefault(candidate => candidate.Id == id);
        _suppressPresetEvents = true;
        SelectedPreset = preset;
        _suppressPresetEvents = false;
        if (preset is not null)
        {
            ApplyPreset(preset);
        }
    }

    private static PriceCalculatorPresetOption[] BuiltInPresets()
    {
        var t = Translations.Instance;
        return
        [
            new PriceCalculatorPresetOption("chat", t.PriceCalculatorPresetChat, true, 35m, 5m, 10m, 50m),
            new PriceCalculatorPresetOption("code", t.PriceCalculatorPresetCode, true, 18m, 70m, 4m, 8m),
            new PriceCalculatorPresetOption("doc", t.PriceCalculatorPresetDoc, true, 55m, 30m, 5m, 10m),
        ];
    }

    private void LoadCustomPresets()
    {
        _customPresets.Clear();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var stored in _settings.PriceCalculatorRatioPresets)
        {
            var name = stored.Name?.Trim();
            if (string.IsNullOrEmpty(stored.Id) || string.IsNullOrEmpty(name) || !seenIds.Add(stored.Id))
            {
                continue; // 脏条目 / 重复 id 丢弃（不让 settings.json 手改坏数据拖垮窗口）
            }

            _customPresets.Add(new PriceCalculatorPresetOption(
                stored.Id,
                name,
                IsBuiltIn: false,
                Math.Max(0m, stored.FreshInputPercent),
                Math.Max(0m, stored.CacheReadPercent),
                Math.Max(0m, stored.CacheWritePercent),
                Math.Max(0m, stored.OutputPercent)));

            if (_customPresets.Count >= MaxCustomPresets)
            {
                break;
            }
        }
    }

    private void LoadRatioPreferences()
    {
        _suppressPresetEvents = true;
        if (_settings.PriceCalculatorRatios is { } saved)
        {
            SetRatioTexts(
                Math.Max(0m, saved.FreshInputPercent),
                Math.Max(0m, saved.CacheReadPercent),
                Math.Max(0m, saved.CacheWritePercent),
                Math.Max(0m, saved.OutputPercent));
            var last = Presets.FirstOrDefault(preset => preset.Id == _settings.PriceCalculatorLastPreset);
            SelectedPreset = last is not null && MatchesPreset(last) ? last : null;
        }
        else
        {
            var preset = Presets.FirstOrDefault(candidate => candidate.Id == _settings.PriceCalculatorLastPreset)
                ?? Presets.FirstOrDefault(candidate => candidate.Id == "code")
                ?? Presets.FirstOrDefault();
            SelectedPreset = preset;
            if (preset is not null)
            {
                SetRatioTexts(preset.FreshInputPercent, preset.CacheReadPercent, preset.CacheWritePercent, preset.OutputPercent);
            }
        }

        _suppressPresetEvents = false;
    }

    private bool MatchesPreset(PriceCalculatorPresetOption preset)
    {
        return TryReadRatioWeights(out var fresh, out var cacheRead, out var cacheWrite, out var output)
               && fresh == preset.FreshInputPercent
               && cacheRead == preset.CacheReadPercent
               && cacheWrite == preset.CacheWritePercent
               && output == preset.OutputPercent;
    }

    // ── 持久化（settings.json 是共享单例；配比编辑防抖，模式 / 预设立即）──

    private static PriceCalculatorUsageMode ParseMode(string mode)
    {
        return string.Equals(mode, ModeRatio, StringComparison.OrdinalIgnoreCase)
            ? PriceCalculatorUsageMode.Ratio
            : PriceCalculatorUsageMode.Detail;
    }

    private void PersistPreferences(bool immediate = false)
    {
        if (_loading)
        {
            return;
        }

        _settings.PriceCalculatorUsageMode = UsageMode == PriceCalculatorUsageMode.Ratio ? ModeRatio : ModeDetail;
        TokenAmountTextParser.TryParseRatioPercent(RatioInputText, out var fresh);
        TokenAmountTextParser.TryParseRatioPercent(RatioCacheReadText, out var cacheRead);
        TokenAmountTextParser.TryParseRatioPercent(RatioCacheWriteText, out var cacheWrite);
        TokenAmountTextParser.TryParseRatioPercent(RatioOutputText, out var output);
        _settings.PriceCalculatorRatios = new PriceCalculatorRatioSetting
        {
            FreshInputPercent = fresh,
            CacheReadPercent = cacheRead,
            CacheWritePercent = cacheWrite,
            OutputPercent = output,
        };
        _settings.PriceCalculatorRatioPresets = _customPresets
            .Select(preset => new PriceCalculatorRatioPresetSetting
            {
                Id = preset.Id,
                Name = preset.Name,
                FreshInputPercent = preset.FreshInputPercent,
                CacheReadPercent = preset.CacheReadPercent,
                CacheWritePercent = preset.CacheWritePercent,
                OutputPercent = preset.OutputPercent,
            })
            .ToList();
        _settings.PriceCalculatorLastPreset = SelectedPreset?.Id ?? string.Empty;

        if (_settingsStore is null)
        {
            return;
        }

        var generation = Interlocked.Increment(ref _persistGeneration);
        _ = SaveAfterDelayAsync(generation, immediate ? 0 : 500);
    }

    private async Task SaveAfterDelayAsync(int generation, int delayMs)
    {
        try
        {
            if (delayMs > 0)
            {
                await Task.Delay(delayMs).ConfigureAwait(false);
            }

            if (generation != Volatile.Read(ref _persistGeneration))
            {
                return; // 有更新的编辑在路上，旧快照作废
            }

            await _settingsStore!.SaveAsync(_settings).ConfigureAwait(false);
        }
        catch
        {
            // 设置写入失败不打断计算；下一次编辑会重试（与设置页同一容错姿态）。
        }
    }
}
