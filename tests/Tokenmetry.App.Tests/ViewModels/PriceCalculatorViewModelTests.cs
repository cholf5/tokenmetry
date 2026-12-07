namespace Tokenmetry.App.Tests.ViewModels;

using System;
using System.Linq;
using Tokenmetry.App.Controls;
using Tokenmetry.App.Localization;
using Tokenmetry.App.Services;
using Tokenmetry.App.ViewModels;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Services;

/// <summary>
/// 模型计价器 VM（I-CALC）：模型清单装配与过滤、实时重算、手动填价兜底、无价模型自动进手动、
/// 非法输入挂起与恢复、语言切换重算。断言语言无关：期望串一律经 UsdCostFormatter /
/// Translations.Instance 现取，与被测代码同一出处。
/// </summary>
public class PriceCalculatorViewModelTests : IDisposable
{
    // 干净数字：输入 $3/M、输出 $15/M、缓存读 $0.3/M；1 亿输入 @80% + 1000 万输出
    // → 命中 $24 + 未命中 $60 + 输出 $150 = $234。
    private const decimal InputPrice = 3m;
    private const decimal OutputPrice = 15m;
    private const decimal CacheReadPrice = 0.3m;

    private readonly ModelCatalog _catalog = new(
        remoteSource: null,
        userDefinitions: new[]
        {
            // 无价用户条目：目录里存在但没有价格数据（计价器自动进手动填价的路径）。
            new ModelDefinitionOverride { Id = "mystery-model" },
        },
        snapshotEntries: new[]
        {
            new ModelPriceEntry
            {
                ModelId = "model-a",
                Provider = "vendor-x",
                InputPerMillion = InputPrice,
                OutputPerMillion = OutputPrice,
                CacheReadPerMillion = CacheReadPrice,
                CacheWritePerMillion = 3.75m,
            },
            new ModelPriceEntry
            {
                ModelId = "model-b",
                Provider = "vendor-y",
                InputPerMillion = 1m,
                OutputPerMillion = 4m,
                CacheReadPerMillion = 0.1m,
            },
        });

    private readonly PriceCalculatorViewModel _vm;

    public PriceCalculatorViewModelTests()
    {
        _vm = new PriceCalculatorViewModel(_catalog);
    }

    public void Dispose()
    {
        _vm.Detach();
    }

    [Fact]
    public void ModelOptions_come_from_catalog_with_priced_first()
    {
        _vm.ModelOptions.Select(o => o.Id).Should().Equal("model-a", "model-b", "mystery-model");
        _vm.ModelOptions.Single(o => o.Id == "mystery-model").HasPrice.Should().BeFalse();
    }

    [Fact]
    public void Search_filters_by_id_and_vendor()
    {
        _vm.SearchText = "model-a";
        _vm.FilteredModelOptions.Select(o => o.Id).Should().Equal("model-a");

        _vm.SearchText = "vendor-y";
        _vm.FilteredModelOptions.Select(o => o.Id).Should().Equal("model-b");

        _vm.SearchText = string.Empty;
        _vm.FilteredModelOptions.Select(o => o.Id).Should().Equal("model-a", "model-b", "mystery-model");
    }

    [Fact]
    public void Live_estimate_splits_input_by_hit_rate()
    {
        _vm.SelectedModel = _vm.ModelOptions.Single(o => o.Id == "model-a");
        _vm.InputTokensText = "1亿";
        _vm.CacheHitRateText = "80";
        _vm.OutputTokensText = "1000万";

        _vm.HasResult.Should().BeTrue();
        _vm.HasHint.Should().BeFalse();
        _vm.TotalCostText.Should().Be(UsdCostFormatter.Format(234m));
        _vm.CacheReadCostText.Should().Be(UsdCostFormatter.Format(24m));
        _vm.FreshInputCostText.Should().Be(UsdCostFormatter.Format(60m));
        _vm.OutputCostText.Should().Be(UsdCostFormatter.Format(150m));
        _vm.BlendedCostText.Should().Be(UsdCostFormatter.FormatPerMillion(234m / 110m));

        // 明细行带 tokens 与单价（"80,000,000 × $0.3000/M" 形态）；单价来自同一格式器。
        _vm.CacheReadDetailText.Should().Contain(
            $"{80_000_000:N0} × {UsdCostFormatter.FormatPerMillion(CacheReadPrice)}");
        _vm.FreshInputDetailText.Should().Contain(
            $"{20_000_000:N0} × {UsdCostFormatter.FormatPerMillion(InputPrice)}");
    }

    [Fact]
    public void Manual_prices_price_the_same_way_with_cache_read_default()
    {
        _vm.ManualPrices = true;
        _vm.ManualInputPriceText = "3";
        _vm.ManualOutputPriceText = "15";
        _vm.InputTokensText = "1,000,000";

        // 缓存读留空 → 输入价 × 0.1（快照解析同规则）；无命中 → 全按输入价。
        _vm.HasResult.Should().BeTrue();
        _vm.TotalCostText.Should().Be(UsdCostFormatter.Format(3m));
        _vm.CacheReadCostText.Should().Be(UsdCostFormatter.Format(0m));

        _vm.CacheHitRateText = "100";
        _vm.TotalCostText.Should().Be(UsdCostFormatter.Format(0.3m));
        _vm.FreshInputCostText.Should().Be(UsdCostFormatter.Format(0m));
    }

    [Fact]
    public void Half_filled_manual_prices_wait_quietly()
    {
        _vm.ManualPrices = true;
        _vm.ManualCacheReadPriceText = "0.3";

        _vm.HasResult.Should().BeFalse();
        _vm.HasHint.Should().BeFalse(); // 没填齐不算错
    }

    [Fact]
    public void Priceless_model_auto_switches_to_manual_and_hints_when_off()
    {
        _vm.SelectedModel = _vm.ModelOptions.Single(o => o.Id == "mystery-model");
        _vm.ManualPrices.Should().BeTrue(); // 自动进手动填价

        _vm.ManualPrices = false; // 用户关掉 → 如实提示无价格数据
        _vm.HasResult.Should().BeFalse();
        _vm.HasHint.Should().BeTrue();
        _vm.HintText.Should().Be(Translations.Instance.PriceCalculatorNoPriceHint);
    }

    [Fact]
    public void Invalid_input_pauses_calculation_then_recovers()
    {
        _vm.SelectedModel = _vm.ModelOptions.Single(o => o.Id == "model-a");
        _vm.InputTokensText = "1,000,000";

        _vm.HasResult.Should().BeTrue();

        _vm.OutputTokensText = "abc";
        _vm.HasResult.Should().BeFalse();
        _vm.HasHint.Should().BeTrue();
        _vm.HintText.Should().Be(Translations.Instance.PriceCalculatorInvalidNumber);

        _vm.OutputTokensText = "5M";
        _vm.HasHint.Should().BeFalse();
        _vm.HasResult.Should().BeTrue();
    }

    [Fact]
    public void Cache_write_is_a_fourth_priced_bucket()
    {
        _vm.SelectedModel = _vm.ModelOptions.Single(o => o.Id == "model-a");
        _vm.InputTokensText = "1M";
        _vm.CacheHitRateText = "0";
        _vm.CacheWriteTokensText = "1M";
        _vm.OutputTokensText = "0";

        // 缓存写缺省价 = 输入价 × 1.25（$3.75/M）：未命中 $3 + 缓存写 $3.75 = $6.75。
        _vm.HasResult.Should().BeTrue();
        _vm.TotalCostText.Should().Be(UsdCostFormatter.Format(6.75m));
        _vm.CacheWriteCostText.Should().Be(UsdCostFormatter.Format(3.75m));
        _vm.CacheWriteDetailText.Should().Contain(UsdCostFormatter.FormatPerMillion(3.75m));
    }

    [Fact]
    public void Manual_cache_write_defaults_to_input_times_1_25()
    {
        _vm.ManualPrices = true;
        _vm.ManualInputPriceText = "4";
        _vm.ManualOutputPriceText = "10";
        _vm.CacheWriteTokensText = "1M";

        // 缓存写留空 → 4 × 1.25 = $5/M；1M 写入 = $5。缓存读留空同理但不参与用量。
        _vm.HasResult.Should().BeTrue();
        _vm.TotalCostText.Should().Be(UsdCostFormatter.Format(5m));
    }

    [Fact]
    public void Ratio_mode_splits_total_and_prices_four_buckets()
    {
        _vm.SelectedModel = _vm.ModelOptions.Single(o => o.Id == "model-a");
        _vm.IsRatioMode = true;
        _vm.TotalTokensText = "1M";
        _vm.RatioInputText = "20";
        _vm.RatioCacheReadText = "65";
        _vm.RatioCacheWriteText = "5";
        _vm.RatioOutputText = "10";

        // 20万 × $3 + 65万 × $0.3 + 5万 × $3.75 + 10万 × $15 = 0.6 + 0.195 + 0.1875 + 1.5 = $2.4825。
        _vm.HasResult.Should().BeTrue();
        _vm.IsRatioNormalized.Should().BeFalse();
        _vm.TotalCostText.Should().Be(UsdCostFormatter.Format(2.4825m));
        _vm.FreshInputDetailText.Should().Contain($"{200_000:N0}");
        _vm.CacheReadDetailText.Should().Contain($"{650_000:N0}");
        _vm.CacheWriteDetailText.Should().Contain($"{50_000:N0}");
        _vm.OutputDetailText.Should().Contain($"{100_000:N0}");
        _vm.ReceiptTokensText.Should().Be(string.Format(
            Translations.Instance.PriceCalculatorTotalTokensFormat,
            TrendChart.FormatCompactTokens(1_000_000)));
    }

    [Fact]
    public void Ratio_mode_normalizes_weights_that_do_not_sum_to_100()
    {
        _vm.SelectedModel = _vm.ModelOptions.Single(o => o.Id == "model-a");
        _vm.IsRatioMode = true;
        _vm.TotalTokensText = "1M";
        _vm.RatioInputText = "2";
        _vm.RatioCacheReadText = "2";
        _vm.RatioCacheWriteText = "2";
        _vm.RatioOutputText = "2";

        // 合计 8% → 按占比归一并明示；四桶各 25 万。
        _vm.IsRatioNormalized.Should().BeTrue();
        _vm.FreshInputDetailText.Should().Contain($"{250_000:N0}");
        _vm.OutputDetailText.Should().Contain($"{250_000:N0}");
    }

    [Fact]
    public void Fill_to_100_rescales_weights_and_keeps_sum()
    {
        _vm.IsRatioMode = true;
        _vm.RatioInputText = "20";
        _vm.RatioCacheReadText = "60";
        _vm.RatioCacheWriteText = "10";
        _vm.RatioOutputText = "10";

        _vm.FillRatioTo100Command.Execute(null);

        var sum = new[]
            {
                _vm.RatioInputText, _vm.RatioCacheReadText, _vm.RatioCacheWriteText, _vm.RatioOutputText,
            }
            .Select(value => decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture))
            .Sum();
        sum.Should().Be(100m);
    }

    [Fact]
    public void Switching_usage_mode_keeps_both_sets_of_values()
    {
        _vm.InputTokensText = "2M";
        _vm.CacheHitRateText = "50";
        _vm.CacheWriteTokensText = "100k";
        _vm.OutputTokensText = "500k";
        _vm.IsRatioMode = true;
        _vm.TotalTokensText = "3M";
        _vm.RatioInputText = "25";

        _vm.IsDetailMode = true;

        _vm.InputTokensText.Should().Be("2M");
        _vm.CacheHitRateText.Should().Be("50");
        _vm.CacheWriteTokensText.Should().Be("100k");
        _vm.OutputTokensText.Should().Be("500k");
        _vm.TotalTokensText.Should().Be("3M");
        _vm.RatioInputText.Should().Be("25");
    }

    [Fact]
    public void Mode_ratios_and_presets_survive_reopen()
    {
        var settings = new AppSettings();
        var first = new PriceCalculatorViewModel(_catalog, settings);
        try
        {
            first.IsRatioMode = true;
            first.RatioInputText = "15";
            first.RatioCacheReadText = "70";
            first.RatioCacheWriteText = "5";
            first.RatioOutputText = "10";
            first.BeginSavePresetCommand.Execute(null);
            first.PresetNameText = "reopen";
            first.ConfirmSavePresetCommand.Execute(null);
        }
        finally
        {
            first.Detach();
        }

        var second = new PriceCalculatorViewModel(_catalog, settings);
        try
        {
            second.UsageMode.Should().Be(PriceCalculatorUsageMode.Ratio);
            second.RatioInputText.Should().Be("15");
            second.RatioCacheReadText.Should().Be("70");
            second.Presets.Should().Contain(preset => preset.Name == "reopen" && !preset.IsBuiltIn);
            second.SelectedPreset!.Name.Should().Be("reopen");
        }
        finally
        {
            second.Detach();
        }
    }

    [Fact]
    public void ReloadSyncedPresets_ReplacesCustomList_AndKeepsCurrentInput()
    {
        var settings = new AppSettings();
        var vm = new PriceCalculatorViewModel(_catalog, settings);
        try
        {
            vm.IsRatioMode = true;
            vm.RatioInputText = "20";
            vm.RatioCacheReadText = "60";
            vm.RatioCacheWriteText = "10";
            vm.RatioOutputText = "10";

            // 模拟设置同步把另一台设备的预设写回 AppSettings（runner 的写回路径）。
            settings.PriceCalculatorRatioPresets =
            [
                new PriceCalculatorRatioPresetSetting
                {
                    Id = "custom-synced",
                    Name = "同步来的",
                    FreshInputPercent = 10m,
                    CacheReadPercent = 80m,
                    CacheWritePercent = 5m,
                    OutputPercent = 5m,
                },
            ];

            vm.ReloadSyncedPresets();

            vm.Presets.Should().Contain(preset => preset.Id == "custom-synced" && !preset.IsBuiltIn);
            vm.RatioInputText.Should().Be("20", "重读预设不等于套用预设，当前输入不动");
        }
        finally
        {
            vm.Detach();
        }
    }

    [Fact]
    public void Language_switch_recomputes_hint_strings()
    {
        var original = Translations.Instance.CurrentLanguage;
        try
        {
            Translations.Instance.SetLanguage(AppLanguage.English);
            _vm.SelectedModel = _vm.ModelOptions.Single(o => o.Id == "mystery-model");
            _vm.ManualPrices = false;

            _vm.HintText.Should().Be(Translations.Instance.PriceCalculatorNoPriceHint);

            Translations.Instance.SetLanguage(AppLanguage.Japanese);
            _vm.HintText.Should().Be(Translations.Instance.PriceCalculatorNoPriceHint);
        }
        finally
        {
            Translations.Instance.SetLanguage(original);
        }
    }
}
