namespace Tokenmetry.App.Tests.Services;

using Tokenmetry.App.Services;
using Tokenmetry.Core.Models;

/// <summary>
/// SettingsSyncKeys.TryWrite 的远端输入防御（审查 #1）：预设清单是不可信复合值，必须按与
/// TimeRangePresetService.TryAdd 相同的封闭词表逐条过滤——null 元素/越界天数一旦落盘，
/// 下次启动装载会抛 NRE 或放大物化窗口（永久启动失败）。
/// </summary>
public sealed class SettingsSyncKeysTests
{
    private const string ValidRolling =
        """{"id":"preset:a1","kind":"RollingDays","offset":0,"days":14}""";

    private const string ValidMonth =
        """{"id":"preset:b2","kind":"Month","offset":-1,"days":7}""";

    [Fact]
    public void CustomTimePresets_ValidEntries_AreWritten()
    {
        var settings = new AppSettings();

        SettingsSyncKeys.TryWrite(settings, SettingsSyncKeys.CustomTimePresets, $"[{ValidRolling},{ValidMonth}]")
            .Should().BeTrue();

        settings.CustomTimePresets.Should().HaveCount(2);
        settings.CustomTimePresets[0].Id.Should().Be("preset:a1");
        settings.CustomTimePresets[0].Days.Should().Be(14);
        settings.CustomTimePresets[1].Kind.Should().Be(nameof(RelativeRangeKind.Month));
    }

    [Fact]
    public void CustomTimePresets_NullEntry_IsDropped()
    {
        var settings = new AppSettings();

        SettingsSyncKeys.TryWrite(settings, SettingsSyncKeys.CustomTimePresets, $"[null,{ValidRolling}]")
            .Should().BeTrue();

        settings.CustomTimePresets.Should().ContainSingle().Which.Id.Should().Be("preset:a1");
    }

    [Fact]
    public void CustomTimePresets_OnlyNullEntries_IsRejected()
    {
        var settings = new AppSettings();
        var before = settings.CustomTimePresets;

        SettingsSyncKeys.TryWrite(settings, SettingsSyncKeys.CustomTimePresets, "[null]")
            .Should().BeFalse("一条都站不住时不得拿空清单覆盖本机");

        settings.CustomTimePresets.Should().BeSameAs(before);
    }

    [Fact]
    public void CustomTimePresets_OutOfDomainDays_IsRejected()
    {
        var settings = new AppSettings();
        var before = settings.CustomTimePresets;

        var value = """[{"id":"preset:big","kind":"RollingDays","offset":0,"days":100000}]""";

        SettingsSyncKeys.TryWrite(settings, SettingsSyncKeys.CustomTimePresets, value)
            .Should().BeFalse("越界天数会放大物化窗口");

        settings.CustomTimePresets.Should().BeSameAs(before);
    }

    [Fact]
    public void CustomTimePresets_UnknownKind_IsDropped()
    {
        var settings = new AppSettings();

        var value = $$"""[{"id":"preset:x","kind":"Fortnight","offset":0,"days":14},{{ValidMonth}}]""";

        SettingsSyncKeys.TryWrite(settings, SettingsSyncKeys.CustomTimePresets, value)
            .Should().BeTrue();

        settings.CustomTimePresets.Should().ContainSingle().Which.Id.Should().Be("preset:b2");
    }

    [Fact]
    public void CustomTimePresets_InvalidId_IsDropped()
    {
        var settings = new AppSettings();

        var value = $$"""[{"id":"not-a-preset","kind":"Week","offset":0,"days":7},{{ValidMonth}}]""";

        SettingsSyncKeys.TryWrite(settings, SettingsSyncKeys.CustomTimePresets, value)
            .Should().BeTrue();

        settings.CustomTimePresets.Should().ContainSingle().Which.Id.Should().Be("preset:b2");
    }

    [Fact]
    public void CustomTimePresets_Duplicates_Collapse()
    {
        var settings = new AppSettings();

        SettingsSyncKeys.TryWrite(settings, SettingsSyncKeys.CustomTimePresets, $"[{ValidMonth},{ValidMonth}]")
            .Should().BeTrue();

        settings.CustomTimePresets.Should().ContainSingle("与添加预设共用去重键");
    }

    [Fact]
    public void CustomTimePresets_EmptyArray_ClearsLocal()
    {
        var settings = new AppSettings();
        settings.CustomTimePresets.Add(new RelativeRangePresetSetting
        {
            Id = "preset:local",
            Kind = nameof(RelativeRangeKind.Week),
            Offset = 0,
            Days = 7,
        });

        SettingsSyncKeys.TryWrite(settings, SettingsSyncKeys.CustomTimePresets, "[]").Should().BeTrue();

        settings.CustomTimePresets.Should().BeEmpty("空清单是合法的远端状态，不是坏编码");
    }

    [Fact]
    public void CustomTimePresets_NameIsTrimmedAndCapped()
    {
        var settings = new AppSettings();
        var longName = new string('名', RelativeRangePresetSetting.MaxNameLength + 10);
        var value = $$"""[{"id":"preset:a1","name":"  {{longName}}  ","kind":"RollingDays","offset":0,"days":14}]""";

        SettingsSyncKeys.TryWrite(settings, SettingsSyncKeys.CustomTimePresets, value)
            .Should().BeTrue();

        // 名称是用户数据（不翻译），远端是不可信输入：trim + 截到上限，超长不放大落盘体积
        settings.CustomTimePresets.Should().ContainSingle()
            .Which.Name.Should().Be(new string('名', RelativeRangePresetSetting.MaxNameLength));
    }

    [Fact]
    public void CustomTimePresets_BlankName_NormalizesToNull()
    {
        var settings = new AppSettings();

        SettingsSyncKeys.TryWrite(
                settings, SettingsSyncKeys.CustomTimePresets,
                """[{"id":"preset:a1","name":"   ","kind":"RollingDays","offset":0,"days":14}]""")
            .Should().BeTrue();

        settings.CustomTimePresets.Should().ContainSingle().Which.Name.Should().BeNull(
            "空名回退自动标签，而不是存一段空白");
    }

    // ---- sharePosterStyleLayouts：远端是不可信输入，脏样式/版式键逐条丢弃 ----

    [Fact]
    public void SharePosterStyleLayouts_ValidEntries_AreWrittenInCanonicalOrder()
    {
        var settings = new AppSettings();

        SettingsSyncKeys.TryWrite(
                settings, SettingsSyncKeys.SharePosterStyleLayouts,
                """{"rhythm":"landscape","overview":"portrait"}""")
            .Should().BeTrue();

        settings.SharePosterStyleLayouts.Keys.Should().Equal(
            new[] { "overview", "rhythm" }, "按样式枚举序归位：Read 侧整表序列化做变更比对，乱序会打成假差异");
        settings.SharePosterStyleLayouts["overview"].Should().Be("portrait");
        settings.SharePosterStyleLayouts["rhythm"].Should().Be("landscape");
    }

    [Fact]
    public void SharePosterStyleLayouts_DirtyEntries_AreDropped()
    {
        var settings = new AppSettings();

        SettingsSyncKeys.TryWrite(
                settings, SettingsSyncKeys.SharePosterStyleLayouts,
                """{"overview":"diagonal","slideshow":"portrait","heatmap":"landscape"}""")
            .Should().BeTrue("站得住的条目照常采纳，只丢脏键");

        settings.SharePosterStyleLayouts.Should().ContainSingle();
        settings.SharePosterStyleLayouts["heatmap"].Should().Be("landscape");
    }

    [Fact]
    public void SharePosterStyleLayouts_AllEntriesDirty_IsRejected()
    {
        var settings = new AppSettings();
        settings.SharePosterStyleLayouts["overview"] = "landscape";

        SettingsSyncKeys.TryWrite(
                settings, SettingsSyncKeys.SharePosterStyleLayouts, """{"slideshow":"diagonal"}""")
            .Should().BeFalse("一条都站不住时不得拿空表覆盖本机");

        settings.SharePosterStyleLayouts["overview"].Should().Be("landscape");
    }

    [Fact]
    public void SharePosterStyleLayouts_EmptyObject_ClearsLocal()
    {
        var settings = new AppSettings();
        settings.SharePosterStyleLayouts["overview"] = "landscape";

        SettingsSyncKeys.TryWrite(settings, SettingsSyncKeys.SharePosterStyleLayouts, "{}").Should().BeTrue();

        settings.SharePosterStyleLayouts.Should().BeEmpty("空表是合法的远端状态：全部样式走默认版式兜底");
    }

    [Fact]
    public void SharePosterStyleLayouts_InvalidJson_IsRejected()
    {
        var settings = new AppSettings();
        settings.SharePosterStyleLayouts["overview"] = "landscape";

        SettingsSyncKeys.TryWrite(settings, SettingsSyncKeys.SharePosterStyleLayouts, "{\"overview\":")
            .Should().BeFalse("坏编码如实拒绝、保留本机值");

        settings.SharePosterStyleLayouts["overview"].Should().Be("landscape");
    }

    // ---- priceCalculatorRatioPresets：自定义配比预设。名称是用户自由文本，id 必须带自定义前缀 ----

    private const string ValidRatio =
        """{"id":"custom-a1","name":"日常编码","freshInputPercent":18,"cacheReadPercent":70,"cacheWritePercent":4,"outputPercent":8}""";

    [Fact]
    public void PriceCalculatorRatioPresets_ValidEntries_AreWritten()
    {
        var settings = new AppSettings();

        SettingsSyncKeys.TryWrite(
                settings, SettingsSyncKeys.PriceCalculatorRatioPresets, $"[{ValidRatio}]")
            .Should().BeTrue();

        var preset = settings.PriceCalculatorRatioPresets.Should().ContainSingle().Subject;
        preset.Id.Should().Be("custom-a1");
        preset.Name.Should().Be("日常编码");
        preset.FreshInputPercent.Should().Be(18m);
        preset.OutputPercent.Should().Be(8m);
    }

    [Fact]
    public void PriceCalculatorRatioPresets_RoundTripsThroughRead()
    {
        var settings = new AppSettings();
        settings.PriceCalculatorRatioPresets.Add(new PriceCalculatorRatioPresetSetting
        {
            Id = "custom-a1",
            Name = "日常编码",
            FreshInputPercent = 18m,
            CacheReadPercent = 70m,
            CacheWritePercent = 4m,
            OutputPercent = 8.5m,
        });

        var wire = SettingsSyncKeys.Read(settings, SettingsSyncKeys.PriceCalculatorRatioPresets);
        wire.Should().NotBeNull();

        var target = new AppSettings();
        SettingsSyncKeys.TryWrite(target, SettingsSyncKeys.PriceCalculatorRatioPresets, wire!)
            .Should().BeTrue();
        target.PriceCalculatorRatioPresets.Should().BeEquivalentTo(settings.PriceCalculatorRatioPresets);
    }

    [Fact]
    public void PriceCalculatorRatioPresets_IdWithoutCustomPrefix_IsDropped()
    {
        var settings = new AppSettings();
        var value = $$"""[{"id":"chat","name":"冒名内置","freshInputPercent":1,"cacheReadPercent":1,"cacheWritePercent":1,"outputPercent":1},{{ValidRatio}}]""";

        SettingsSyncKeys.TryWrite(settings, SettingsSyncKeys.PriceCalculatorRatioPresets, value)
            .Should().BeTrue();

        settings.PriceCalculatorRatioPresets.Should().ContainSingle().Which.Id.Should().Be("custom-a1");
    }

    [Fact]
    public void PriceCalculatorRatioPresets_OnlyInvalidIds_IsRejected()
    {
        var settings = new AppSettings();
        var before = settings.PriceCalculatorRatioPresets;

        SettingsSyncKeys.TryWrite(
                settings, SettingsSyncKeys.PriceCalculatorRatioPresets,
                """[{"id":"code","name":"冒名内置","freshInputPercent":1,"cacheReadPercent":1,"cacheWritePercent":1,"outputPercent":1}]""")
            .Should().BeFalse("id 不带自定义前缀会遮蔽内置项");

        settings.PriceCalculatorRatioPresets.Should().BeSameAs(before);
    }

    [Fact]
    public void PriceCalculatorRatioPresets_BlankName_IsDropped()
    {
        var settings = new AppSettings();
        var value = $$"""[{"id":"custom-x","name":"   ","freshInputPercent":1,"cacheReadPercent":1,"cacheWritePercent":1,"outputPercent":1},{{ValidRatio}}]""";

        SettingsSyncKeys.TryWrite(settings, SettingsSyncKeys.PriceCalculatorRatioPresets, value)
            .Should().BeTrue();

        settings.PriceCalculatorRatioPresets.Should().ContainSingle().Which.Id.Should().Be("custom-a1");
    }

    [Fact]
    public void PriceCalculatorRatioPresets_NameIsTrimmedAndCapped()
    {
        var settings = new AppSettings();
        var longName = new string('名', PriceCalculatorRatioPresetSetting.MaxNameLength + 10);
        var value = $$"""[{"id":"custom-a1","name":"  {{longName}}  ","freshInputPercent":18,"cacheReadPercent":70,"cacheWritePercent":4,"outputPercent":8}]""";

        SettingsSyncKeys.TryWrite(settings, SettingsSyncKeys.PriceCalculatorRatioPresets, value)
            .Should().BeTrue();

        var preset = settings.PriceCalculatorRatioPresets.Should().ContainSingle().Subject;
        preset.Name.Should().Be(new string('名', PriceCalculatorRatioPresetSetting.MaxNameLength));
    }

    [Fact]
    public void PriceCalculatorRatioPresets_NegativePercent_ClampedToZero()
    {
        var settings = new AppSettings();

        SettingsSyncKeys.TryWrite(
                settings, SettingsSyncKeys.PriceCalculatorRatioPresets,
                """[{"id":"custom-a1","name":"负权重","freshInputPercent":-5,"cacheReadPercent":1,"cacheWritePercent":1,"outputPercent":1}]""")
            .Should().BeTrue();

        settings.PriceCalculatorRatioPresets.Should().ContainSingle()
            .Which.FreshInputPercent.Should().Be(0m);
    }

    [Fact]
    public void PriceCalculatorRatioPresets_DuplicateIds_Collapse()
    {
        var settings = new AppSettings();

        SettingsSyncKeys.TryWrite(
                settings, SettingsSyncKeys.PriceCalculatorRatioPresets, $"[{ValidRatio},{ValidRatio}]")
            .Should().BeTrue();

        settings.PriceCalculatorRatioPresets.Should().ContainSingle("稳定 id 即身份");
    }

    [Fact]
    public void PriceCalculatorRatioPresets_CapsAtMaxCount()
    {
        var settings = new AppSettings();
        var entries = string.Join(",", Enumerable.Range(0, PriceCalculatorRatioPresetSetting.MaxCount + 5)
            .Select(i => $$"""{"id":"custom-{{i}}","name":"预设{{i}}","freshInputPercent":1,"cacheReadPercent":1,"cacheWritePercent":1,"outputPercent":1}"""));

        SettingsSyncKeys.TryWrite(
                settings, SettingsSyncKeys.PriceCalculatorRatioPresets, $"[{entries}]")
            .Should().BeTrue();

        settings.PriceCalculatorRatioPresets.Should().HaveCount(PriceCalculatorRatioPresetSetting.MaxCount);
    }

    [Fact]
    public void PriceCalculatorRatioPresets_EmptyArray_ClearsLocal()
    {
        var settings = new AppSettings();
        settings.PriceCalculatorRatioPresets.Add(new PriceCalculatorRatioPresetSetting
        {
            Id = "custom-local",
            Name = "本机预设",
            FreshInputPercent = 25m,
            CacheReadPercent = 25m,
            CacheWritePercent = 25m,
            OutputPercent = 25m,
        });

        SettingsSyncKeys.TryWrite(settings, SettingsSyncKeys.PriceCalculatorRatioPresets, "[]")
            .Should().BeTrue();

        settings.PriceCalculatorRatioPresets.Should().BeEmpty("空清单是合法的远端状态，不是坏编码");
    }

    [Fact]
    public void PriceCalculatorRatioPresets_InvalidJson_IsRejected()
    {
        var settings = new AppSettings();
        settings.PriceCalculatorRatioPresets.Add(new PriceCalculatorRatioPresetSetting
        {
            Id = "custom-local",
            Name = "本机预设",
        });

        SettingsSyncKeys.TryWrite(
                settings, SettingsSyncKeys.PriceCalculatorRatioPresets, "[{\"id\":")
            .Should().BeFalse("坏编码如实拒绝、保留本机值");

        settings.PriceCalculatorRatioPresets.Should().ContainSingle();
    }
}
