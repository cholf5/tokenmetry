using Tokenmetry.Infrastructure.Configuration;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Tokenmetry.App.Localization;
using Tokenmetry.App.Services;
using Tokenmetry.App.Update;
using Tokenmetry.App.ViewModels;
using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;

namespace Tokenmetry.App.Tests.ViewModels;

/// <summary>
/// 设置页 VM 测试（S-004 收缩为应用偏好）：主题 / 语言 / 刷新间隔 / 关窗行为 / 开机自启的
/// 全自动保存语义。数据源表、重扫、模型目录与别名映射在 DataPricingViewModelTests。
/// </summary>
public class SettingsViewModelTests
{
    [Fact]
    public void Constructor_InitializesFromSettingsAndPaths()
    {
        var settings = new AppSettings
        {
            RefreshMinutes = 20
        };
        var paths = new AppPaths("C:\\Users\\tester\\AppData\\Local\\Tokenmetry");

        var viewModel = CreateViewModel(settings, paths, new FakeSettingsStore());

        viewModel.RefreshMinutesText.Should().Be("20");
        viewModel.CacheDbPath.Should().Be(System.IO.Path.Combine(paths.AppDataDirectory, "tokenmetry.db"));
        viewModel.SettingsFilePath.Should().Be(System.IO.Path.Combine(paths.AppDataDirectory, "settings.json"));
    }

    // ---- 分享海报默认值（P5b/P7）：只决定生成对话框的起值，改完即落盘 ----

    [Fact]
    public void SharePosterDefaults_SeedFromSettingsAndFallBackOnDirtyValues()
    {
        var settings = new AppSettings
        {
            SharePosterLayout = "landscape",
            SharePosterTheme = "light",
            SharePosterProjectMask = "full",
            SharePosterStyle = "heatmap",
        };

        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), new FakeSettingsStore());

        viewModel.SharePosterLayoutOption.Value.Should().Be("landscape");
        viewModel.SharePosterThemeOption.Value.Should().Be("light");
        viewModel.SharePosterMaskOption.Value.Should().Be("full");
        viewModel.DefaultSharePosterLayout.Should().Be(SharePosterLayout.Landscape);
        viewModel.DefaultSharePosterTheme.Should().Be(SharePosterTheme.Light);
        viewModel.DefaultSharePosterProjectMask.Should().Be(SharePosterProjectMask.Full);
        viewModel.DefaultSharePosterStyle.Should().Be(SharePosterStyle.Heatmap);

        // 手改 settings.json 的脏值：如实回落默认（不半渲染、不抛）
        var dirty = new AppSettings
        {
            SharePosterLayout = "diagonal",
            SharePosterTheme = "sepia",
            SharePosterProjectMask = "mosaic",
            SharePosterStyle = "slideshow",
        };
        var fallback = CreateViewModel(dirty, new AppPaths("C:\\tokenmetry"), new FakeSettingsStore());

        fallback.DefaultSharePosterLayout.Should().Be(SharePosterLayout.Portrait);
        fallback.DefaultSharePosterTheme.Should().Be(SharePosterTheme.FollowApp);
        fallback.DefaultSharePosterProjectMask.Should().Be(SharePosterProjectMask.Off);
        // 样式记忆脏值回落 null（= 从未选过，打开时跟随范围），不谎报成某个具体样式
        fallback.DefaultSharePosterStyle.Should().BeNull();
    }

    [Fact]
    public void SharePosterDefaults_PersistImmediately()
    {
        var settings = new AppSettings();
        var store = new FakeSettingsStore();
        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), store);

        viewModel.SharePosterLayoutOption = SharePosterOptions.ForLayout(SharePosterLayout.Landscape);
        viewModel.SharePosterThemeOption = SharePosterOptions.ForTheme(SharePosterTheme.Dark);
        viewModel.SharePosterMaskOption = SharePosterOptions.ForMask(SharePosterProjectMask.Partial);

        settings.SharePosterLayout.Should().Be("landscape");
        settings.SharePosterTheme.Should().Be("dark");
        settings.SharePosterProjectMask.Should().Be("partial");
        store.SaveCalls.Should().BeGreaterThanOrEqualTo(3, "全自动保存：三项各自改完即落盘");
    }

    [Fact]
    public void ApplySharePosterLastUsed_WritesStyleMemorySyncsCombosAndPersists()
    {
        // 对话框选项即存的回写入口：样式记忆 + 每样式版式记忆 + 页边距 + 两组默认档一起落到
        // settings.json，设置页 ComboBox 的选中实例同步（否则页面停留在旧选择，与磁盘不一致）。
        // 默认版式不再由对话框回写（修订十一）：单版式样式的强制收口会冲掉它。
        var settings = new AppSettings { SharePosterLayout = "landscape" };
        var store = new FakeSettingsStore();
        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), store);

        viewModel.ApplySharePosterLastUsed(new SharePosterDialogChoices(
            SharePosterStyle.Rhythm,
            SharePosterLayout.Landscape,
            SharePosterTheme.Dark,
            SharePosterProjectMask.Partial,
            36,
            new Dictionary<SharePosterStyle, SharePosterLayout>
            {
                [SharePosterStyle.Rhythm] = SharePosterLayout.Landscape,
                [SharePosterStyle.Overview] = SharePosterLayout.Landscape,
            }));

        settings.SharePosterStyle.Should().Be("rhythm");
        viewModel.DefaultSharePosterStyle.Should().Be(SharePosterStyle.Rhythm);
        settings.SharePosterMargin.Should().Be(36);
        viewModel.DefaultSharePosterMargin.Should().Be(36);
        settings.SharePosterStyleLayouts.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["overview"] = "landscape",
            ["rhythm"] = "landscape",
        });
        // 记忆表按样式枚举序归位：settings.json 的 diff 与设置同步的值比对依赖确定顺序
        settings.SharePosterStyleLayouts.Keys.Should().Equal("overview", "rhythm");
        viewModel.DefaultSharePosterStyleLayouts[SharePosterStyle.Overview].Should().Be(SharePosterLayout.Landscape);
        settings.SharePosterLayout.Should().Be("landscape", "对话框不回写默认版式，设置页的兜底值不被冲掉");
        settings.SharePosterTheme.Should().Be("dark");
        settings.SharePosterProjectMask.Should().Be("partial");
        viewModel.SharePosterThemeOption.Value.Should().Be("dark");
        viewModel.SharePosterMaskOption.Value.Should().Be("partial");
        store.SaveCalls.Should().BeGreaterThanOrEqualTo(1, "对话框选项即存：回写后落盘");
    }

    [Fact]
    public void SharePosterStyleLayouts_DirtyKeysAreDroppedOnRead()
    {
        // 手改/旧版 settings.json 的脏键：未知样式与未知版式如实丢弃，不谎报成某个具体档
        var settings = new AppSettings
        {
            SharePosterStyleLayouts = new Dictionary<string, string>
            {
                ["overview"] = "landscape",
                ["slideshow"] = "portrait",
                ["tray"] = "diagonal",
            },
        };

        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), new FakeSettingsStore());

        var layouts = viewModel.DefaultSharePosterStyleLayouts;
        layouts.Should().HaveCount(1);
        layouts[SharePosterStyle.Overview].Should().Be(SharePosterLayout.Landscape);
    }

    [Fact]
    public void SharePosterStyleLayouts_EmptyTable_FallsBackToDefaultLayout()
    {
        // 旧 settings.json（无记忆表字段）：全部样式回落设置页默认版式，行为与修订十一前一致
        var settings = new AppSettings { SharePosterLayout = "landscape" };

        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), new FakeSettingsStore());

        viewModel.DefaultSharePosterStyleLayouts.Should().BeEmpty();
        viewModel.DefaultSharePosterLayout.Should().Be(SharePosterLayout.Landscape);
    }

    [Fact]
    public void SharePosterStyleLayouts_NullField_BehavesLikeEmptyTable()
    {
        // 手改 settings.json 的 "sharePosterStyleLayouts": null：JSON null 会覆盖属性初始化器，
        // 装载后字段本身是 null——按空表处理，开海报对话框不能 NRE
        var settings = new AppSettings { SharePosterLayout = "landscape" };
        settings.SharePosterStyleLayouts = null!;

        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), new FakeSettingsStore());

        viewModel.DefaultSharePosterStyleLayouts.Should().BeEmpty();
        viewModel.DefaultSharePosterLayout.Should().Be(SharePosterLayout.Landscape);
    }

    // ---- I-045：采集文件日志开关 + 「打开日志文件夹」出口 ----

    [Fact]
    public void Constructor_SeedsFileLoggingEnabledFromSettings()
    {
        var settings = new AppSettings { FileLoggingEnabled = false };

        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), new FakeSettingsStore());

        viewModel.FileLoggingEnabled.Should().BeFalse("开关初始值来自 settings.json（默认开）");
    }

    [Fact]
    public void FileLoggingToggle_PersistsImmediately()
    {
        var settings = new AppSettings { FileLoggingEnabled = true };
        var store = new FakeSettingsStore();
        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), store);

        viewModel.FileLoggingEnabled = false;

        settings.FileLoggingEnabled.Should().BeFalse("切换即写回设置");
        store.SaveCalls.Should().BeGreaterThan(0, "全自动保存：改完即落盘");
    }

    [Fact]
    public void OpenLogFolder_invokes_launcher_with_log_directory()
    {
        string? opened = null;
        var paths = new AppPaths("C:\\Users\\tester\\AppData\\Local\\Tokenmetry");
        var viewModel = CreateViewModel(new AppSettings(), paths, new FakeSettingsStore(),
            openLogFolder: path => opened = path);

        viewModel.OpenLogFolderCommand.Execute(null);

        opened.Should().Be(paths.LogDirectory);
        paths.LogDirectory.Should().Contain("logs");
    }

    // ---- 本地路径区「打开目录」出口（S-007）：显示路径的用途就是去看/备份/排障，动作必须一步可达 ----

    [Fact]
    public void OpenDataFolder_invokes_launcher_with_app_data_directory()
    {
        // 按钮目标 = 两个文件共同的所在目录（缓存库与设置文件同目录，不每行配一个按钮）。
        string? opened = null;
        var paths = new AppPaths("C:\\Users\\tester\\AppData\\Local\\Tokenmetry");
        var viewModel = CreateViewModel(new AppSettings(), paths, new FakeSettingsStore(),
            openDataFolder: path => opened = path);

        viewModel.AppDataDirectory.Should().Be(paths.AppDataDirectory);
        viewModel.OpenDataFolderCommand.Execute(null);

        opened.Should().Be(paths.AppDataDirectory);
    }

    // ---- I-041：关于区法律信息行的单一出处接线（版权 = 程序集属性 / URL = UpdateAssets）----
    // 断言语言无关（不断言中文/英文文案）；<Copyright> 被从 Directory.Build.props 删掉时这里抓到空串。

    [Fact]
    public void AboutLegalInfo_UsesAssemblyAndUpdateAssetsAsSingleSource()
    {
        var viewModel = CreateViewModel(new AppSettings(), new AppPaths("C:\\tokenmetry"), new FakeSettingsStore());

        viewModel.AboutCopyright.Should().NotBeNullOrWhiteSpace().And.Contain("cholf5");
        viewModel.AboutRepositoryUrl.Should().Be($"https://github.com/{UpdateAssets.Repository}");
        viewModel.AboutLicenseUrl.Should().Be($"https://github.com/{UpdateAssets.Repository}/blob/main/LICENSE");
    }

    // ---- 全自动保存（无保存按钮：各设置项改完即生效并落盘）----

    [Fact]
    public void ThemeChange_AppliesAndPersistsImmediately()
    {
        var settings = new AppSettings();
        var store = new FakeSettingsStore();
        var themeService = new FakeThemeService();
        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), store, themeService);

        viewModel.SelectedTheme = SettingsViewModel.ThemeOptions.First(o => o.Value == "dark");

        themeService.LastAppliedMode.Should().Be("dark");
        settings.Theme.Should().Be("dark");
        store.SaveCalls.Should().Be(1);
    }

    [Fact]
    public void RefreshMinutesTextChange_WithValidValue_PersistsAndClearsError()
    {
        var settings = new AppSettings { RefreshMinutes = 15 };
        var store = new FakeSettingsStore();
        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), store);

        viewModel.RefreshMinutesText = "45";

        settings.RefreshMinutes.Should().Be(45);
        store.SaveCalls.Should().Be(1);
        viewModel.RefreshMinutesError.Should().BeNull();
    }

    [Fact]
    public void RefreshMinutesTextChange_WithInvalidValue_ShowsInlineErrorAndDoesNotPersist()
    {
        var settings = new AppSettings { RefreshMinutes = 15 };
        var store = new FakeSettingsStore();
        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), store);

        viewModel.RefreshMinutesText = "0";

        settings.RefreshMinutes.Should().Be(15); // 非法不落盘，保留上一个合法值
        store.SaveCalls.Should().Be(0);
        viewModel.RefreshMinutesError.Should().Be(Translations.Instance.RefreshIntervalOutOfRange);

        viewModel.RefreshMinutesText = "abc";
        viewModel.RefreshMinutesError.Should().Be(Translations.Instance.RefreshIntervalMustBeNumber);
        store.SaveCalls.Should().Be(0);

        viewModel.RefreshMinutesText = "30"; // 回到合法 → 落盘 + 提示清除
        settings.RefreshMinutes.Should().Be(30);
        store.SaveCalls.Should().Be(1);
        viewModel.RefreshMinutesError.Should().BeNull();
    }

    [Fact]
    public void MinimizeToTrayOnCloseToggle_PersistsImmediately()
    {
        // S-005：关窗行为开关全自动保存；消费者 = MainWindow.OnClosing 的关窗分派。
        var settings = new AppSettings { MinimizeToTrayOnClose = true };
        var store = new FakeSettingsStore();
        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), store);

        viewModel.MinimizeToTrayOnClose = false;

        settings.MinimizeToTrayOnClose.Should().BeFalse();
        store.SaveCalls.Should().Be(1);

        viewModel.MinimizeToTrayOnClose = true;

        settings.MinimizeToTrayOnClose.Should().BeTrue();
        store.SaveCalls.Should().Be(2);
    }

    // ---- 开机自启动（S-006：OS 注册 = IAutoStartManager，注册失败回滚开关且不落盘）----

    [Fact]
    public void Constructor_SeedsAutoStartOnBootFromSettings()
    {
        var settings = new AppSettings { AutoStartOnBoot = true };

        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), new FakeSettingsStore());

        viewModel.AutoStartOnBoot.Should().BeTrue();
    }

    [Fact]
    public void AutoStartOnBootToggle_RegistersOsAndPersistsImmediately()
    {
        var settings = new AppSettings();
        var store = new FakeSettingsStore();
        var manager = new FakeAutoStartManager();
        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), store, autoStartManager: manager);

        viewModel.AutoStartOnBoot = true;

        manager.Calls.Should().Equal(true);
        settings.AutoStartOnBoot.Should().BeTrue();
        store.SaveCalls.Should().Be(1);

        viewModel.AutoStartOnBoot = false;

        manager.Calls.Should().Equal(true, false);
        settings.AutoStartOnBoot.Should().BeFalse();
        store.SaveCalls.Should().Be(2);
    }

    [Fact]
    public void AutoStartOnBootToggle_WhenOsRegistrationFails_RevertsToggleAndDoesNotPersist()
    {
        // OS 未生效不落盘：settings 与 OS 状态保持一致；开关回滚显示（字段直写，不重入回调）。
        var settings = new AppSettings();
        var store = new FakeSettingsStore();
        var manager = new FakeAutoStartManager { SetEnabledException = new InvalidOperationException("registry denied") };
        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), store, autoStartManager: manager);

        viewModel.AutoStartOnBoot = true;

        manager.Calls.Should().HaveCount(1);        // 尝试过注册
        viewModel.AutoStartOnBoot.Should().BeFalse(); // 开关回滚显示
        settings.AutoStartOnBoot.Should().BeFalse();  // settings 保持旧值
        store.SaveCalls.Should().Be(0);               // 不落盘
    }

    [Fact]
    public void SettingsChange_WhenStoreFails_KeepsUiEffectiveAndDoesNotThrow()
    {
        // best-effort 自动保存：磁盘失败不阻断 UI 已生效的更改（诊断日志，下次更改重试）。
        var settings = new AppSettings();
        var store = new FakeSettingsStore { SaveException = new InvalidOperationException("cannot write") };
        var themeService = new FakeThemeService();
        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), store, themeService);

        viewModel.SelectedTheme = SettingsViewModel.ThemeOptions.First(o => o.Value == "dark");

        themeService.LastAppliedMode.Should().Be("dark"); // UI 侧生效
        settings.Theme.Should().Be("dark");           // 内存设置生效
        store.SavedSettings.Should().BeNull();        // 落盘失败（待下次更改重试）
    }

    [Fact]
    public void Constructor_ResolvesThemePreferenceFromSettings()
    {
        var settings = new AppSettings { Theme = "dark" };

        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), new FakeSettingsStore());

        viewModel.SelectedTheme.Should().Be(SettingsViewModel.ThemeOptions.Single(o => o.Value == "dark"));
    }

    [Fact]
    public void Constructor_WithUnknownThemePreference_FallsBackToSystem()
    {
        var settings = new AppSettings { Theme = "sepia" };

        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), new FakeSettingsStore());

        viewModel.SelectedTheme.Value.Should().Be("system");
    }

    // ---- 外观画板（ThemePalette × Theme 画板×模式两维；机制与 Theme 全链路同构）----

    [Fact]
    public void Constructor_ResolvesPalettePreferenceFromSettings()
    {
        var settings = new AppSettings { Theme = "light", ThemePalette = "nord" };

        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), new FakeSettingsStore());

        viewModel.SelectedPalette.Value.Should().Be("nord");
        // 单档画板（Nord 只有夜间）：模式显示强制唯一档，日间/系统档不可用，但不回写存储的模式偏好
        viewModel.SelectedTheme.Value.Should().Be("dark");
        viewModel.IsLightModeAvailable.Should().BeFalse();
        viewModel.IsDarkModeAvailable.Should().BeTrue();
        viewModel.IsSystemModeAvailable.Should().BeFalse();
        viewModel.HasSingleModeNote.Should().BeTrue();
        viewModel.SingleModeNote.Should().Contain("Nord");
        viewModel.EffectiveThemeOptions.Should().ContainSingle().Which.Value.Should().Be("dark");
        settings.Theme.Should().Be("light");
    }

    [Fact]
    public void Constructor_WithUnknownPalettePreference_FallsBackToDefault()
    {
        var settings = new AppSettings { ThemePalette = "sepia" };

        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), new FakeSettingsStore());

        viewModel.SelectedPalette.Value.Should().Be("default");
        viewModel.IsLightModeAvailable.Should().BeTrue();
        viewModel.IsDarkModeAvailable.Should().BeTrue();
        viewModel.IsSystemModeAvailable.Should().BeTrue();
        viewModel.HasSingleModeNote.Should().BeFalse();
    }

    [Fact]
    public void PaletteChange_AppliesPersistsAndCoercesModeDisplayWithoutOverwritingStoredMode()
    {
        var settings = new AppSettings { Theme = "light" };
        var store = new FakeSettingsStore();
        var themeService = new FakeThemeService();
        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), store, themeService);

        viewModel.SelectedPalette = SettingsViewModel.PaletteOptions.First(o => o.Value == "nord");

        themeService.LastAppliedPalette.Should().Be("nord"); // UI 侧生效
        settings.ThemePalette.Should().Be("nord");           // 内存设置生效
        store.SaveCalls.Should().Be(1);                      // 即落盘
        viewModel.SelectedTheme.Value.Should().Be("dark");   // 模式显示按画板归口
        settings.Theme.Should().Be("light");                 // 存储的模式偏好不被归口值覆盖
        viewModel.IsLightModeAvailable.Should().BeFalse();
        viewModel.IsDarkModeAvailable.Should().BeTrue();
        viewModel.IsSystemModeAvailable.Should().BeFalse();

        // 切回多档画板：模式显示恢复用户原日间偏好
        viewModel.SelectedPalette = SettingsViewModel.PaletteOptions.First(o => o.Value == "solarized");
        viewModel.SelectedTheme.Value.Should().Be("light");
        viewModel.IsLightModeAvailable.Should().BeTrue();
        viewModel.IsDarkModeAvailable.Should().BeTrue();
        viewModel.IsSystemModeAvailable.Should().BeTrue();
        viewModel.HasSingleModeNote.Should().BeFalse();
        themeService.LastAppliedPalette.Should().Be("solarized");
    }

    [Fact]
    public void EffectiveThemeOptions_FollowDeclaredModes_NotAHardCodedDarkSlot()
    {
        // 回归：旧实现把「单档画板」硬编码成 ThemeOptions[1]（夜间）。目录里目前没有只有日间的
        // 画板，用合成画板守住这条语义——否则将来补一套只有日间的画板，界面会显示「夜间」
        // 而实际应用的是日间。
        var lightOnly = new ThemePaletteInfo("light-only", ["light"], null, [], []);
        SettingsViewModel.OptionsFor(lightOnly)
            .Should().ContainSingle().Which.Value.Should().Be("light");

        SettingsViewModel.OptionsFor(ThemePaletteCatalog.Default).Select(option => option.Value)
            .Should().Equal("light", "dark", "system");
    }

    [Fact]
    public void ModeCardSelection_ChangesModeOnlyWhenChecked()
    {
        var settings = new AppSettings { Theme = "light" };
        var store = new FakeSettingsStore();
        var themeService = new FakeThemeService();
        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), store, themeService);

        viewModel.IsLightModeSelected.Should().BeTrue();
        viewModel.IsDarkModeSelected.Should().BeFalse();

        viewModel.IsSystemModeSelected = true; // 点「跟随系统」卡 = 选中并落盘
        viewModel.SelectedTheme.Value.Should().Be("system");
        settings.Theme.Should().Be("system");
        themeService.LastAppliedMode.Should().Be("system");
        viewModel.IsLightModeSelected.Should().BeFalse();
        viewModel.IsSystemModeSelected.Should().BeTrue();

        // 组内互斥会自动把其它卡置为未选中（TwoWay 回调 false）：不得因此改模式
        viewModel.IsDarkModeSelected = false;
        viewModel.SelectedTheme.Value.Should().Be("system");
        settings.Theme.Should().Be("system");
    }

    // ---- 界面语言（system / zh / zh-hant / en / ja / ko / pt-br / ru，机制与 Theme 全链路同构）----

    [Fact]
    public void Constructor_ResolvesLanguagePreferenceFromSettings()
    {
        var settings = new AppSettings { Language = "en" };

        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), new FakeSettingsStore());

        viewModel.SelectedLanguage.Should().Be(SettingsViewModel.LanguageOptions.Single(o => o.Value == "en"));
    }

    [Theory]
    [InlineData("zh-hant")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("pt-br")]
    [InlineData("ru")]
    [InlineData("es")]
    [InlineData("de")]
    [InlineData("fr")]
    public void Constructor_ResolvesNewLanguagePreferencesFromSettings(string code)
    {
        // D-024 新语种：持久化的新语言代码要能对回稳定选项实例（未知值才回落 system）。
        var settings = new AppSettings { Language = code };

        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), new FakeSettingsStore());

        viewModel.SelectedLanguage.Should().Be(SettingsViewModel.LanguageOptions.Single(o => o.Value == code));
    }

    [Fact]
    public void Constructor_WithUnknownLanguagePreference_FallsBackToSystem()
    {
        var settings = new AppSettings { Language = "klingon" };

        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), new FakeSettingsStore());

        viewModel.SelectedLanguage.Value.Should().Be("system");
    }

    [Fact]
    public void SelectedLanguageChange_PersistsImmediately_WithoutWaitingForSaveButton()
    {
        // 对齐 stupid-dict 的语言切换语义：改完即落盘（真机反馈：不即时持久化重启会回退）。
        var settings = new AppSettings();
        var store = new FakeSettingsStore();
        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), store);
        var originalLanguage = Translations.Instance.CurrentLanguage;
        try
        {
            viewModel.SelectedLanguage = SettingsViewModel.LanguageOptions.First(o => o.Value == "en");

            store.SaveCalls.Should().Be(1); // 切换即保存，不等「保存设置」
            settings.Language.Should().Be("en");
        }
        finally
        {
            Translations.Instance.SetLanguage(originalLanguage); // 进程级单例，恢复基线避免污染其他用例
        }
    }

    [Fact]
    public void SelectedLanguageChange_RetranslatesOptionLabels()
    {
        // 选项 Label 实时刷新（稳定实例 + RefreshLabel，规避 ComboBox 快照坑）。
        var originalLanguage = Translations.Instance.CurrentLanguage;
        try
        {
            var viewModel = CreateViewModel(new AppSettings(), new AppPaths("C:\\tokenmetry"), new FakeSettingsStore());

            viewModel.SelectedLanguage = SettingsViewModel.LanguageOptions.First(o => o.Value == "en");

            Translations.Instance.CurrentLanguage.Should().Be(AppLanguage.English);
            SettingsViewModel.ThemeOptions.Single(o => o.Value == "light").Label.Should().Be("Light");
            SettingsViewModel.LanguageOptions.Single(o => o.Value == "zh").Label.Should().Be("简体中文");
        }
        finally
        {
            Translations.Instance.SetLanguage(originalLanguage);
        }
    }

    // ---- 页面描述符（S-004 拆分后设置页 = 应用偏好）----

    [Fact]
    public void Page_DescriptorMatchesSettingsNavigationEntry()
    {
        var viewModel = CreateViewModel(new AppSettings(), new AppPaths("C:\\tokenmetry"), new FakeSettingsStore());

        viewModel.Page.Id.Should().Be(PageId.Settings);
        viewModel.Page.Title.Should().Be("设置");
        viewModel.Page.Subtitle.Should().Be("主题、语言与刷新偏好；改完即生效并自动保存");
    }

    // ---- 更新检查（I-039：状态行/按钮随检查结果切换；文案断言语言无关，只碰状态布尔与版本数字）----

    [Fact]
    public async Task UpdateSection_constructor_syncs_known_available_state_from_service()
    {        // 托盘里查过「发现新版本」再打开设置页：构造即显示结论而非空白。
        var (service, _) = await Tokenmetry.App.Tests.Update.UpdateServiceTestsHelper.CreateChecked(
            latestTag: "v0.3.0", currentVersion: "v0.2.0");
        var viewModel = CreateViewModel(new AppSettings(), new AppPaths("C:\\tokenmetry"), new FakeSettingsStore(), updateService: service);

        viewModel.IsUpdateAvailable.Should().BeTrue();
        viewModel.UpdateStatusText.Should().Contain("0.3.0");
    }

    [Fact]
    public async Task CheckUpdate_command_reports_up_to_date_without_download_buttons()
    {
        var settings = new AppSettings();
        var service = Tokenmetry.App.Tests.Update.UpdateServiceTestsHelper.CreateService(
            latestTag: "v0.2.0", currentVersion: "v0.2.0");
        var viewModel = CreateViewModel(settings, new AppPaths("C:\\tokenmetry"), new FakeSettingsStore(), updateService: service);

        await viewModel.CheckUpdateCommand.ExecuteAsync(null);

        viewModel.IsUpdateAvailable.Should().BeFalse();
        viewModel.UpdateStatusText.Should().Contain("0.2.0");
    }

    [Fact]
    public async Task CheckUpdate_command_reports_available_and_shows_download_buttons()
    {
        var service = Tokenmetry.App.Tests.Update.UpdateServiceTestsHelper.CreateService(
            latestTag: "v0.3.0", currentVersion: "v0.2.0");
        var viewModel = CreateViewModel(new AppSettings(), new AppPaths("C:\\tokenmetry"), new FakeSettingsStore(), updateService: service);

        await viewModel.CheckUpdateCommand.ExecuteAsync(null);

        viewModel.IsUpdateAvailable.Should().BeTrue();
        viewModel.UpdateStatusText.Should().Contain("0.3.0");
    }

    // ---- 跨入口同步（首个公开发布前补）：启动期静默周检发现新版本后，设置页必须自己跟上 ----

    [Fact]
    public async Task UpdateSection_follows_service_changes_from_other_surfaces()
    {
        // 老用户的升级路径：启动 30 秒后静默周检（或托盘菜单）发现新版本 → 进设置页点「下载更新包」。
        // 页 VM 是 DI 单例、不实现 INavigationAware，旧实现只在构造时读一次状态，于是按钮一直隐藏。
        var service = Tokenmetry.App.Tests.Update.UpdateServiceTestsHelper.CreateService(
            latestTag: "v0.3.0", currentVersion: "v0.2.0");
        var viewModel = CreateViewModel(new AppSettings(), new AppPaths("C:\\tokenmetry"), new FakeSettingsStore(), updateService: service);
        viewModel.UiPost = action => action(); // 测试宿主无 dispatcher：内联执行

        viewModel.IsUpdateAvailable.Should().BeFalse(); // 构造时服务还是 Idle

        await service.CheckNowAsync(); // 另一个入口（托盘 / 后台周检）查完了

        viewModel.IsUpdateAvailable.Should().BeTrue();
        viewModel.UpdateStatusText.Should().Contain("0.3.0");
    }

    [Fact]
    public async Task CheckUpdate_command_failure_lands_in_status_text_not_exception()
    {
        var service = Tokenmetry.App.Tests.Update.UpdateServiceTestsHelper.CreateFailing();
        var viewModel = CreateViewModel(new AppSettings(), new AppPaths("C:\\tokenmetry"), new FakeSettingsStore(), updateService: service);

        await viewModel.CheckUpdateCommand.ExecuteAsync(null);

        viewModel.IsUpdateAvailable.Should().BeFalse();
        viewModel.UpdateStatusText.Should().NotBeNullOrEmpty();
    }

    // 版本号一拍板立就暴露：状态行的「已是最新（vX）」与「当前版本」曾读静态程序集版本，
    // 注入了基线的服务下会显示与本地基线不一致的版号（升 0.3.0 时既有用例当场变红）。
    [Fact]
    public async Task About_version_and_up_to_date_line_follow_the_injected_baseline()
    {
        var service = Tokenmetry.App.Tests.Update.UpdateServiceTestsHelper.CreateService(
            latestTag: "v0.7.8", currentVersion: "v0.7.8");
        var viewModel = CreateViewModel(new AppSettings(), new AppPaths("C:\\tokenmetry"), new FakeSettingsStore(), updateService: service);

        viewModel.UpdateAppVersion.Should().Be("0.7.8");

        await viewModel.CheckUpdateCommand.ExecuteAsync(null);

        viewModel.UpdateStatusText.Should().Contain("0.7.8");
    }

    // 已安装副本点「下载更新」= 只下载 + 校验 + 备好安装器，不动手；真正拉起安装器的是「重启并更新」。
    // 这条拆开是有意的：下载几十 MB 和「现在就把应用关掉重装」不是一件事，混在一个按钮里
    // 用户没有任何反悔余地（旧实现点下载就等于提交重启）。
    [Fact]
    public async Task DownloadUpdate_stages_the_installer_and_restart_command_starts_it()
    {
        var installerStarted = false;
        var service = Tokenmetry.App.Tests.Update.UpdateServiceTestsHelper.CreateService(
            latestTag: "v0.3.1",
            currentVersion: "v0.3.0",
            downloader: new UpdateDownloadService(
                Tokenmetry.App.Tests.Update.UpdateServiceTestsHelper.AssetAndChecksum([0x4D, 0x5A, 1, 2, 3]),
                downloadDirectory: System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"tokenmetry-vm-install-{Guid.NewGuid():N}"),
                revealOverride: _ => throw new InvalidOperationException("installed copy must not reveal the installer")),
            installer: new UpdateInstaller((_, _) =>
            {
                installerStarted = true;
                return true;
            }),
            windowsInstalledCopy: true);
        var viewModel = CreateViewModel(new AppSettings(), new AppPaths("C:\\tokenmetry"), new FakeSettingsStore(), updateService: service);

        await service.CheckNowAsync();
        await viewModel.DownloadUpdateCommand.ExecuteAsync(null);

        installerStarted.Should().BeFalse();
        viewModel.IsUpdateReadyToRestart.Should().BeTrue();
        viewModel.UpdateStatusText.Should().Be(Translations.Instance.BannerReadyTitle);
        viewModel.IsInstalledCopy.Should().BeTrue();

        viewModel.RestartUpdateCommand.Execute(null);

        installerStarted.Should().BeTrue();
        viewModel.UpdateStatusText.Should().Be(Translations.Instance.UpdateInstalling);
    }

    // ---- 同步通道回显（启用后连接方式/地址/令牌的归类） ----

    [Theory]
    [InlineData("https://relay.example", "https://relay.example", true)]
    [InlineData("https://relay.example/", "https://relay.example", true)]
    [InlineData("HTTPS://RELAY.EXAMPLE", "https://relay.example", true)]
    [InlineData("http://127.0.0.1:8080", "https://relay.example", false)]
    [InlineData("https://relay.example", "", false)]
    public void IsOfficialRelayEndpoint_ClassifiesByCompiledOfficialUrl(string endpoint, string official, bool expected) =>
        SettingsViewModel.IsOfficialRelayEndpoint(endpoint, official).Should().Be(expected);

    // ---- 官方实例暂未开放（产品短期不部署官方实例，用户一律走自建中继） ----

    [Fact]
    public void OfficialMode_IsUnavailable_AndCannotBeSelected()
    {
        var viewModel = CreateViewModel(new AppSettings(), new AppPaths("C:\\tokenmetry"), new FakeSettingsStore());

        viewModel.IsOfficialAvailable.Should().BeFalse("官方常量未配置 = 官方实例未开放");

        viewModel.IsOfficialMode = true;

        viewModel.IsOfficialMode.Should().BeFalse("未开放时不允许停在官方通道");
    }

    // ---- helpers ----
    private static SettingsViewModel CreateViewModel(
        AppSettings settings,
        AppPaths paths,
        FakeSettingsStore store,
        IThemeService? themeService = null,
        FakeAutoStartManager? autoStartManager = null,
        Tokenmetry.App.Update.UpdateService? updateService = null,
        Action<string>? openDataFolder = null,
        Action<string>? openLogFolder = null)
    {
        return new SettingsViewModel(
            settings,
            paths,
            store,
            themeService ?? new FakeThemeService(),
            autoStartManager ?? new FakeAutoStartManager(),
            updateService,
            openDataFolder,
            openLogFolder);
    }

    private sealed class FakeThemeService : IThemeService
    {
        public string? LastAppliedPalette { get; private set; }

        public string? LastAppliedMode { get; private set; }

        public string AppliedPaletteId => LastAppliedPalette ?? "default";

#pragma warning disable CS0067 // 测试桩不触发 Applied：图表重绘信号路径由 headless 测试覆盖
        public event EventHandler? Applied;
#pragma warning restore CS0067

        public void Apply(string? palettePreference, string? modePreference)
        {
            LastAppliedPalette = palettePreference;
            LastAppliedMode = modePreference;
        }
    }

    private sealed class FakeAutoStartManager : IAutoStartManager
    {
        public List<bool> Calls { get; } = new();

        public Exception? SetEnabledException { get; init; }

        public void SetEnabled(bool enabled)
        {
            Calls.Add(enabled);
            if (SetEnabledException != null)
            {
                throw SetEnabledException;
            }
        }
    }

    private sealed class FakeSettingsStore : IAppSettingsStore
    {
        public int SaveCalls { get; private set; }
        public AppSettings? SavedSettings { get; private set; }
        public Exception? SaveException { get; init; }

        public Task<AppSettings> LoadAsync(CancellationToken ct = default)
        {
            return Task.FromResult(new AppSettings());
        }

        public Task SaveAsync(AppSettings settings, CancellationToken ct = default)
        {
            SaveCalls++;
            if (SaveException != null)
            {
                throw SaveException;
            }

            SavedSettings = settings;
            return Task.CompletedTask;
        }
    }
}
