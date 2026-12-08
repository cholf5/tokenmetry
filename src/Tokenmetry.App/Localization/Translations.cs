using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Tokenmetry.App.Common;

namespace Tokenmetry.App.Localization;

/// <summary>
/// 全部 UI 文案的唯一出处（移植 stupid-dict 的方案，不引入 i18n 库）：
/// 简体中文字典为源（<see cref="Zh"/>，key = nameof(属性)，漏 key 时 <see cref="Get"/> 回落显示
/// 属性名——遗漏自暴露），其余语种字典（En / ZhHant / Ja / Ko / PtBr / Ru，字典体在 partial 分文件）
/// 只放译文。
/// <para>回退链（<see cref="FallbackChain"/>）：ja / ko / pt-BR / ru 缺项 → 英文 → 简体；
/// zh-Hant 缺项 → 简体（同语言变体露简体比露英文可读）；en 缺项 → 简体。链按设计不被触发——
/// 各语种全量覆盖由 TranslationsTests 固化（Q-010 纪律扩展到全部语种），回落只是漏译安全网。</para>
/// <para>XAML 经 <c>{Binding 属性, Source={x:Static loc:Translations.Instance}}</c> 消费；
/// <see cref="SetLanguage"/> 重建合并字典后对全部属性一次性 raise PropertyChanged——
/// 绑定不重启实时切换；命令式渲染的订阅方以 PropertyChanged(CurrentLanguage) 作为
/// 「每次切换一次」的信号做重译（同 stupid-dict 的 CurrentLanguage 信号约定）。</para>
/// <para>语言偏好持久化在 AppSettings.Language（统一小写："system"/"zh"/"zh-hant"/"en"/"ja"/
/// "ko"/"pt-br"/"ru"/"es"/"de"/"fr"，未知值回落 system），启动时 App 在创建主窗/托盘前
/// ApplyPreference 一次。瞬态文案（toast、一次性状态行）保持出现时的语言，不做回溯重译
/// （同 stupid-dict 既定取舍）。</para>
/// </summary>
public sealed partial class Translations : INotifyPropertyChanged
{
    // 注意：静态字段按文本顺序初始化——Zh/En/AllPropertyNames 必须先于 Instance 声明，
    // 否则单例构造读到的字典还是 null（C# 静态初始化顺序陷阱）。
    private static readonly Dictionary<string, string> Zh = new()
    {
        // ── 导航与页面头（ShellPages.PageDescriptor 按下标取用）──
        [nameof(NavOverview)] = "总览",
        [nameof(NavSessions)] = "会话明细",
        [nameof(NavAgents)] = "Agent 统计",
        [nameof(NavModels)] = "模型统计",
        [nameof(NavProjects)] = "项目统计",
        [nameof(NavTime)] = "时间分析",
        [nameof(NavCost)] = "成本分析",
        [nameof(NavDataPricing)] = "数据与计价",
        [nameof(NavSettings)] = "设置",
        [nameof(OverviewTitle)] = "Token 使用概览",
        [nameof(OverviewSubtitle)] = "统一查看不同 Agent 的使用量、成本与工作负载",
        [nameof(SessionsTitle)] = "会话明细",
        [nameof(SessionsSubtitle)] = "从汇总下钻到单次 Agent 会话，支持搜索与组合筛选",
        [nameof(AgentsTitle)] = "Agent 统计",
        [nameof(AgentsSubtitle)] = "比较不同工具的使用强度、成本与会话规模",
        [nameof(ModelsTitle)] = "模型统计",
        [nameof(ModelsSubtitle)] = "模型维度的使用量与成本，不把价格差异隐藏在总量中",
        [nameof(ProjectsTitle)] = "项目统计",
        [nameof(ProjectsSubtitle)] = "按工作目录聚合，观察 Token 消耗集中在哪些代码库或任务",
        [nameof(TimeTitle)] = "时间分析",
        [nameof(TimeSubtitle)] = "识别使用高峰、工作时段分布与长会话",
        [nameof(CostTitle)] = "成本分析",
        [nameof(CostSubtitle)] = "区分真实计费、模型价格估算与无法估价的数据",
        [nameof(DataPricingTitle)] = "数据与计价",
        [nameof(DataPricingSubtitle)] = "多 Agent 统一统计的关键是来源适配、去重和口径透明",
        [nameof(SettingsTitle)] = "设置",
        [nameof(SettingsSubtitle)] = "主题、语言与刷新偏好；改完即生效并自动保存",

        // ── 顶部栏（MainWindow.axaml + MainWindowViewModel）──
        [nameof(TopbarTimeRange)] = "时间范围",
        [nameof(TopbarAgent)] = "Agent",
        [nameof(TopbarModel)] = "模型",
        [nameof(TopbarProject)] = "项目",
        [nameof(TopbarDevice)] = "设备",
        [nameof(TopbarHost)] = "宿主",
        [nameof(TopbarFilters)] = "筛选",
        [nameof(TopbarFilterReset)] = "重置全部",
        [nameof(TopbarFilterClearTooltipFormat)] = "清除{0}筛选：{1}",
        [nameof(AllHosts)] = "所有宿主",
        [nameof(StatusStarting)] = "启动中…",
        [nameof(StatusScanning)] = "正在扫描本地数据…",
        [nameof(StatusNoLocalData)] = "未检出本地数据",
        [nameof(StatusSourceError)] = "数据源错误（本轮刷新失败）",
        [nameof(StatusReady)] = "本地数据源就绪",
        [nameof(NotRefreshedYet)] = "尚未刷新",
        [nameof(LastUpdatedFormat)] = "最近更新 {0:HH:mm}",
        [nameof(TooltipRefreshNow)] = "立即刷新本地数据",

        // ── 首次初始化遮罩（MainWindow.axaml + MainWindowViewModel）──
        [nameof(InitializingTitle)] = "正在初始化数据…",
        [nameof(InitializingSubtitle)] = "首次启动正在扫描本机各 Agent 的会话记录并解析计费，完成后自动显示，无需手动刷新",

        // ── 会话页（SessionsView 表头 / 详情弹层；右栏专属 key 已随 2026-10-18 右栏撤除删除）──
        [nameof(LabelModels)] = "模型",
        [nameof(LabelProjectDir)] = "项目 / 目录",
        [nameof(DetailClose)] = "关闭",
        [nameof(DetailFirstActivity)] = "首次活动",
        [nameof(DetailCacheWrite)] = "缓存写入",
        [nameof(DetailCacheWrite5m)] = "其中 5 分钟缓存",
        [nameof(DetailCacheWrite1h)] = "其中 1 小时缓存",

        // ── 全局筛选选项（FilterStateService / RelativeRangeSpec）──
        // 滚动档文案由 TimeRangeRollingDays 格式键生成（最近 {0} 天），与旧 TimeRange7/30/90 固定键逐位相同（D-020）
        [nameof(TimeRangeToday)] = "今日",
        [nameof(TimeRangeYesterday)] = "昨天",
        [nameof(TimeRangeThisWeek)] = "本周",
        [nameof(TimeRangeLastWeek)] = "上周",
        [nameof(TimeRangeThisMonth)] = "本月",
        [nameof(TimeRangeLastMonth)] = "上月",
        [nameof(TimeRangeRollingDays)] = "最近 {0} 天",
        [nameof(TimeRangeAll)] = "全部时间",
        [nameof(TimeRangeCustom)] = "自定义",
        [nameof(TimeRangeCustomDates)] = "自定义日期",
        [nameof(TimeRangeCustomEntry)] = "自定义范围…",
        [nameof(TimeRangeCustomPanelTitle)] = "自定义时间范围",
        [nameof(TimeRangeCustomBack)] = "返回",
        [nameof(TimeRangeCustomFrom)] = "开始日期",
        [nameof(TimeRangeCustomTo)] = "结束日期",
        [nameof(TimeRangeCustomDateFormatHint)] = "格式：yyyy-MM-dd",
        [nameof(TimeRangeCustomInvalidDate)] = "日期格式无效，请使用 yyyy-MM-dd",
        [nameof(TimeRangeCustomStartAfterEnd)] = "开始日期不能晚于结束日期",
        [nameof(TimeRangeCustomSummaryFormat)] = "{0} – {1}",
        [nameof(TimeRangeCustomDaysFormat)] = "{0} 天",
        [nameof(TimeRangeCustomApply)] = "应用",
        [nameof(TimeRangeCustomCancel)] = "取消",
        [nameof(TimeRangeTimelineName)] = "数据密度时间轴",
        [nameof(TimeRangeTimelineHelp)] = "拖动左右手柄选择起止日期；键盘 ←/→ 调整开始日期，Shift+←/→ 调整结束日期",
        [nameof(TimeRangeTimelineLoading)] = "正在加载数据密度…",
        [nameof(TimeRangeTimelineEmpty)] = "当前筛选下没有可用数据",
        [nameof(TimeRangePresetsSection)] = "我的预设",
        [nameof(TimeRangeAddPreset)] = "添加预设",
        [nameof(TimeRangeQuickSpanFormat)] = "+{0}",
        [nameof(TimeRangeQuickSpanHelpFormat)] = "将结束日期设为开始日期后 {0} 天（含端点）",
        [nameof(TimeRangeCalendarHelp)] = "方向键移动日期，Enter 或空格选起点与终点，PageUp/PageDown 整体翻月",
        [nameof(TimeRangeCalendarPreviousMonths)] = "上一个月",
        [nameof(TimeRangeCalendarNextMonths)] = "下一个月",
        [nameof(TimePresetDaysLabel)] = "天数",
        [nameof(TimePresetDelete)] = "删除此预设",
        [nameof(TimePresetErrorInvalid)] = "参数超出可选范围",
        [nameof(TimePresetErrorDays)] = "天数需在 2–365 之间",
        [nameof(TimePresetErrorLimit)] = "预设最多 {0} 个",
        [nameof(TimePresetErrorDuplicate)] = "与既有档位重复",
        [nameof(TimePresetManage)] = "管理预设",
        [nameof(TimePresetManagerTitle)] = "管理时间预设",
        [nameof(TimePresetNameLabel)] = "名称",
        [nameof(TimePresetNameWatermark)] = "留空则自动命名，如：冲刺期",
        [nameof(TimePresetRangeLabel)] = "范围",
        [nameof(TimePresetRangeRollingN)] = "最近 N 天",
        [nameof(TimePresetPreviewLabel)] = "日期预览",
        [nameof(TimePresetSaveAction)] = "保存",
        [nameof(TimePresetDoneAction)] = "完成",
        [nameof(TimePresetDeleteConfirm)] = "再次点击确认删除",
        [nameof(TimePresetErrorBuiltIn)] = "该范围已是内置档，无需预设",
        [nameof(TimePresetErrorNameTaken)] = "名称已被使用",
        [nameof(TimePresetEmpty)] = "还没有预设",
        [nameof(AllAgents)] = "所有 Agent",
        [nameof(AllDevices)] = "全部设备",
        [nameof(SyncTitle)] = "跨设备同步",
        [nameof(SyncEnable)] = "启用同步",
        [nameof(SyncDisable)] = "关闭同步",
        [nameof(SyncModeOfficial)] = "官方实例",
        [nameof(SyncModeSelfHosted)] = "自建中继",
        [nameof(SyncOfficialUnavailableHint)] = "官方实例暂未开放，请自行部署中继服务器，并使用「自建中继」接入同步。",
        [nameof(SyncEndpoint)] = "服务器地址",
        [nameof(SyncToken)] = "访问令牌",
        [nameof(SyncConnection)] = "连接方式",
        [nameof(SyncShowToken)] = "显示令牌",
        [nameof(SyncHideToken)] = "隐藏令牌",
        [nameof(SyncLoginGitHub)] = "使用 GitHub 登录",
        [nameof(SyncDeviceName)] = "设备名称",
        [nameof(SyncDevices)] = "设备",
        [nameof(SyncRename)] = "改名",
        [nameof(SyncRemove)] = "移除",
        [nameof(SyncRemoveConfirmTitle)] = "移除设备",
        [nameof(SyncNow)] = "立即同步",
        [nameof(SyncLastSync)] = "上次同步",
        [nameof(SyncStatusIdle)] = "已就绪",
        [nameof(SyncStatusSyncing)] = "同步中…",
        [nameof(SyncStatusError)] = "同步失败",
        [nameof(ThisDevice)] = "本机",
        [nameof(SyncRemoveConfirmMessage)] = "移除后该设备的用量行将从账号删除，其他设备会在下一次同步时清退其本地副本。",
        [nameof(SyncDisabledHint)] = "默认不上传、不登录。启用后各设备的聚合用量在所选中继上汇合，任何一台机器都能看到账号下全部设备的并集（只同步聚合事实，不含提示词与代码）。",
        [nameof(SyncCredentialsRequired)] = "请先填写服务器地址与访问令牌，再启用同步。",
        [nameof(SyncRelayVersion)] = "中转版本",
        [nameof(SyncRelayVersionUnknown)] = "未知",
        [nameof(SyncRelayVersionOutdatedWarning)] = "中继版本过旧，跨设备数据可能重复或缺失。请升级中继后重新同步。",
        [nameof(SyncRelayVersionUnknownWarning)] = "中继未上报版本，可能是旧版中继；跨设备数据可能重复或缺失。",
        [nameof(SyncRelayVersionNewerWarning)] = "中继版本比本应用新，请更新本应用以获得完整同步能力。",
        [nameof(SyncCopyRelayUpgradeCommand)] = "复制升级命令",
        [nameof(SyncRelayUpgradeDocs)] = "查看升级文档",
        [nameof(SyncRelaySnapshotRejected)] = "中继版本过旧，整份快照未被接受；已暂停推送，升级中继后会自动恢复。",
        [nameof(SettingsSyncSection)] = "同步应用设置",
        [nameof(SettingsSyncHint)] = "仅同步外观（画板与明暗）、界面语言、海报默认值、自定义时间预设与计价器配比预设；开机自启、关窗行为、刷新间隔、日志与模型价格始终留在本机。",
        [nameof(SettingsSyncConflictTitle)] = "首次同步需要确认",
        [nameof(SettingsSyncConflictBody)] = "云端已有其他设备的设置，且与本机不同。请选择以哪一种为准；也可以让本机配置不参与设置同步。",
        [nameof(SettingsSyncConflictUseRemote)] = "采用云端设置",
        [nameof(SettingsSyncConflictUseLocal)] = "保留本机设置",
        [nameof(SettingsSyncConflictKeepLocal)] = "本机配置不同步",
        [nameof(LeaderboardSection)] = "排行榜",
        [nameof(LeaderboardOptIn)] = "在榜单中展示我的账号",
        [nameof(LeaderboardOptInHint)] = "仅上报账号级 token 与成本聚合；关闭即从榜单移除并删除服务端聚合记录。",
        [nameof(LeaderboardDisplayName)] = "展示名",
        [nameof(LeaderboardSave)] = "保存",
        [nameof(LeaderboardViewOnWeb)] = "在网页查看",
        [nameof(AllModels)] = "全部模型",
        [nameof(AllProjects)] = "全部项目",

        // ── 托盘（TrayService）──
        [nameof(TrayTooltip)] = "Tokenmetry — Token 成本监控",
        [nameof(TrayTodaySummaryFormat)] = "今日: {0} tok, 成本 {1}, 缓存命中 {2}",
        [nameof(TrayTodayNoData)] = "今日: —（尚无数据）",
        [nameof(TrayOpenWindow)] = "打开主窗",
        [nameof(TrayRefreshNow)] = "立即刷新",
        [nameof(TraySettings)] = "设置",
        [nameof(TrayExit)] = "退出",
        // S-005：首次关窗的一次性选择弹窗（MainWindow 模态弹窗——in-app toast 在主窗隐藏后无处渲染）
        [nameof(FirstCloseDialogTitle)] = "要退出 Tokenmetry 吗？",
        [nameof(FirstCloseDialogBody)] = "选择「缩到托盘」：主窗关闭后应用继续在系统托盘运行，后台采集刷新不中断，可随时从托盘重新打开主窗；选择「直接退出」：彻底退出应用。此行为之后可在「设置」页更改。",
        [nameof(FirstCloseExitButton)] = "直接退出",
        [nameof(FirstCloseTrayButton)] = "缩到托盘",

        // ── 状态栏快捷信息窗（D-015 StatusPopoverView / StatusPopoverViewModel）──
        [nameof(PopoverLiveIdle)] = "实时",
        [nameof(PopoverLiveActive)] = "工作中",
        [nameof(PopoverScanning)] = "扫描中…",
        [nameof(PopoverTodayTokens)] = "今日 Token",
        [nameof(PopoverTodayTokensCap)] = "跨所有 Agent",
        [nameof(PopoverCacheHit)] = "缓存命中",
        [nameof(PopoverCacheCaption)] = "缓存读取",
        [nameof(PopoverSegCache)] = "缓存",
        [nameof(PopoverTopAgents)] = "主要 Agent",
        [nameof(PopoverTopModels)] = "主要模型",
        [nameof(PopoverRecentSessions)] = "最近会话 →",
        [nameof(PopoverOpenStats)] = "打开完整统计 →",
        [nameof(PopoverActiveBannerTitleFormat)] = "{0} 正在工作",
        [nameof(PopoverActiveBannerTitle)] = "正在工作",
        [nameof(PopoverActiveBannerSubtitleFormat)] = "当前速度 {0} · 按刷新增量估算",
        [nameof(PopoverRowRateFormat)] = "当前 {0}",
        [nameof(PopoverRowLastActiveFormat)] = "最近活动 {0:HH:mm}",
        // Q-011 今日花费异常徽标：Ratio 有值走紧凑倍数，无值通用文案（不伪造倍数）
        [nameof(PopoverCostWarnBadgeFormat)] = "↑{0:0.0}× 均值",
        [nameof(PopoverCostWarnBadge)] = "成本异常",

        // ── 设置页（SettingsView / SettingsViewModel）──
        [nameof(SourcesPanelTitle)] = "已识别的数据源",
        [nameof(ThSource)] = "数据源",
        [nameof(ThStatus)] = "状态",
        [nameof(ThLastScan)] = "最近扫描",
        [nameof(ThRecords)] = "记录数",
        [nameof(SourceMetaIdle)] = "状态与记录数来自上次采集扫描 · 记录数为增量累计值",
        [nameof(SourceMetaScanning)] = "扫描中…（按源逐个执行，完成后统一刷新）",
        [nameof(SourceMetaScanFailed)] = "上次扫描未完成——下表为最近一次成功快照，可能非本轮数据",
        [nameof(StatusInProgressFormat)] = "● 正在处理 {0}/{1}",
        [nameof(ScanIdle)] = "重新扫描（全部源）",
        [nameof(ScanRunning)] = "扫描中…",
        [nameof(StatusOk)] = "● 已连接",
        [nameof(StatusPartial)] = "● 部分数据",
        [nameof(StatusNoData)] = "● 未检出",
        [nameof(StatusError)] = "● 扫描失败（本轮跳过）",
        [nameof(StatusNotScanned)] = "● 尚未扫描",
        [nameof(CaliberTitle)] = "统计口径",
        [nameof(BadgeAlways)] = "始终生效",
        [nameof(BadgeNotProvided)] = "未提供",
        [nameof(CaliberDedupText)] = "按 Agent + Session ID 去重",
        [nameof(CaliberDedupNote)] = "消息级去重与会话事实按 agent + session_id 幂等 upsert，采集管道内建行为",
        [nameof(CaliberSplitText)] = "区分输入、输出、缓存读取与缓存写入",
        [nameof(CaliberSplitNote)] = "统一记录与 facts 存储固定四向拆分 Token",
        [nameof(CaliberUnknownPriceText)] = "未知模型价格显示为「未知」",
        [nameof(CaliberUnknownPriceNote)] = "缺价模型成本显式标记未知、绝不折算为 0（未知成本纪律）",
        [nameof(CaliberMergeText)] = "将不同 Agent 的疑似同一任务自动合并（谨慎启用）",
        [nameof(CaliberMergeNote)] = "跨 Agent 任务合并尚未实现；原型开关不落地，避免无效果的假开关",
        [nameof(CaliberLocalOnlyText)] = "所有原始记录默认仅在本机处理",
        [nameof(CaliberLocalOnlyNote)] = "适配器直读本机日志与账本；联网仅拉取模型价格表，原始记录不出本机",
        [nameof(AliasPanelTitle)] = "模型聚合（别名映射）",
        [nameof(AliasPanelHint)] = "不同来源对同一模型的命名不同（大小写、厂商前缀、别名，如 GLM-5.3-Flash / glm-5.3-flash / ark/glm-5.3-flash）。把原始模型名（按本地数据原样、精确匹配）映射到统一的规范名后，模型统计与分布按规范名合并为一行；修改后重新进入统计页即生效。",
        [nameof(AliasEmpty)] = "尚无映射规则",
        [nameof(AliasSourceLabel)] = "原始模型名",
        [nameof(AliasTargetLabel)] = "规范名（统计显示名）",
        [nameof(AliasSourcePlaceholder)] = "输入或从候选选择，如 ark/glm-5.3-flash",
        [nameof(AliasTargetPlaceholder)] = "如 glm-5.3-flash",
        [nameof(AliasAdd)] = "＋ 添加映射",
        [nameof(AliasRemove)] = "移除",
        [nameof(AliasErrorRequired)] = "原始模型名与规范名都不能为空",
        [nameof(AliasErrorSame)] = "原始模型名与规范名相同，无需映射",
        [nameof(AliasErrorTargetUnknown)] = "目标模型不在模型目录中——请从候选中选择已存在的模型 ID",
        [nameof(AliasCandidatesHint)] = "候选来自本机数据中出现过的模型名（按用量排序）；也可输入任意字符串，为尚未出现的来源预留映射。",
        [nameof(ModelRowAddModel)] = "新增此模型…",
        [nameof(ModelRowAddMapping)] = "添加映射…",
        [nameof(AppearanceTitle)] = "外观与通用",
        [nameof(LabelTheme)] = "主题",
        [nameof(ThemeLight)] = "日间",
        [nameof(ThemeDark)] = "夜间",
        [nameof(ThemeSystem)] = "跟随系统",
        [nameof(ThemeHint)] = "切换后立即生效并自动保存（重启后保持）。",
        [nameof(ThemePaletteDefault)] = "默认",
        [nameof(ThemeModeLabel)] = "模式",
        [nameof(ThemeModeHint)] = "日间 / 夜间 / 跟随系统；仅提供夜间模式的画板会固定为夜间。",
        [nameof(ThemeOnlyLightBadge)] = "仅浅色",
        [nameof(ThemeOnlyDarkBadge)] = "仅深色",
        [nameof(ThemeOnlyLightNote)] = "{0} 仅提供浅色配色",
        [nameof(ThemeOnlyDarkNote)] = "{0} 仅提供深色配色",
        [nameof(LabelLanguage)] = "界面语言",
        [nameof(LanguageSystem)] = "跟随系统",
        [nameof(LanguageZh)] = "简体中文",
        [nameof(LanguageZhHant)] = "繁體中文",
        [nameof(LanguageEn)] = "English",
        [nameof(LanguageJa)] = "日本語",
        [nameof(LanguageKo)] = "한국어",
        [nameof(LanguagePtBr)] = "Português (Brasil)",
        [nameof(LanguageRu)] = "Русский",
        [nameof(LanguageEs)] = "Español",
        [nameof(LanguageDe)] = "Deutsch",
        [nameof(LanguageFr)] = "Français",
        [nameof(LanguageHint)] = "切换后立即生效并自动保存（重启后保持）。",
        [nameof(LabelRefreshInterval)] = "刷新间隔（分钟）",
        [nameof(RefreshIntervalMustBeNumber)] = "刷新间隔必须是数字",
        [nameof(RefreshIntervalOutOfRange)] = "刷新间隔必须在 1–1440 分钟之间（当前值保持不变）",
        [nameof(RefreshHint)] = "修改即时保存；于下次启动后台刷新服务时生效。",
        // S-005：关窗行为开关（消费者 = MainWindow.OnClosing 的关窗分派）
        [nameof(CheckMinimizeToTrayOnClose)] = "关闭窗口时最小化到系统托盘",
        [nameof(CheckMinimizeToTrayOnCloseHint)] = "关闭主窗后应用仍在托盘运行、继续定时刷新；彻底退出用托盘菜单「退出」。关闭此开关后，点关闭按钮将直接退出应用。",
        // S-006：开机自启动开关（OS 注册 = IAutoStartManager；--autostart 启动静默常驻托盘）
        [nameof(CheckAutoStartOnBoot)] = "开机自启动（登录时随系统启动）",
        [nameof(CheckAutoStartOnBootHint)] = "登录系统时自动启动并常驻托盘，不弹主窗（从托盘图标或菜单唤回）；关闭后自下次登录起不再自动启动。",
        // I-045：采集文件日志开关与日志入口
        [nameof(CheckFileLogging)] = "记录采集日志（推荐开启）",
        [nameof(CheckFileLoggingHint)] = "把采集进度、每源耗时与解析失败写入本地日志文件（只含路径/计数/耗时/异常，绝不含会话内容），遇到「卡住」「无数据」类问题可凭日志一次定位。关闭后不再写入任何日志文件。",
        [nameof(LabelLogFile)] = "采集日志",
        [nameof(SettingsOpenLogFolder)] = "打开日志文件夹",
        [nameof(LocalPathsTitle)] = "本地路径",
        [nameof(LabelCacheDb)] = "缓存数据库",
        [nameof(LabelSettingsFile)] = "设置文件",
        [nameof(SettingsOpenDataFolder)] = "在文件管理器中打开",
        // I-039 关于区（版本 + 更新检查）
        [nameof(AboutTitle)] = "关于",
        [nameof(LabelCurrentVersion)] = "当前版本",
        // I-041 关于区法律信息行（AGPL-3.0 §7(d) Appropriate Legal Notices：版权 + 无担保声明）
        [nameof(LabelCopyright)] = "版权",
        [nameof(LabelLicense)] = "许可",
        [nameof(LabelRepository)] = "仓库",
        [nameof(AboutWarrantyHint)] = "本程序不提供任何担保；依 GNU AGPL-3.0 条款分发。",
        // 「关于」区求 Star 行：整句文案，句中「Star」为链接词（GitHub 专名不进 i18n，LinkTextBlock 拆句渲染）
        [nameof(AboutStarHint)] = "用得顺手？去仓库点个免费的 Star 吧——不花一分钱，但作者能开心很久，维护热情也能多续航几个月。",
        [nameof(SettingsCheckUpdate)] = "检查更新",
        [nameof(SettingsDownloadUpdate)] = "下载更新包",
        [nameof(SettingsOpenReleasePage)] = "打开 Release 页",
        [nameof(UpdateChecking)] = "检查中…",
        [nameof(UpdateUpToDate)] = "已是最新版本（{0}）",
        [nameof(UpdateAvailableFormat)] = "发现新版本 {0}",
        [nameof(UpdateCheckFailed)] = "检查失败：{0}",
        [nameof(UpdateDownloading)] = "下载中…",
        [nameof(UpdateDownloadingPercent)] = "下载中… {0}%",
        [nameof(UpdateDownloaded)] = "已保存到 {0}，已尝试在文件管理器中显示",
        [nameof(UpdateDownloadFailed)] = "下载失败：{0}",
        [nameof(AboutHint)] = "更新会下载到本机、校验 SHA-256 后就绪，点「重启」即完成替换与重开，无需手动解压。若目录不可写，会退回到下载并打开所在位置。",
        [nameof(AboutHintInstaller)] = "已安装副本：更新以静默安装完成，就地升级，路径与固定入口都不变，装完自动重启应用。",
        [nameof(UpdateInstalling)] = "正在重启并应用更新…",
        // 主窗顶部更新横幅（UpdateBannerViewModel）：提醒 → 进度 → 重启生效 → 收尾提示
        [nameof(BannerAvailableTitle)] = "发现新版本 {0}",
        [nameof(BannerAvailableDetail)] = "当前版本 {0}。下载并校验后就绪，重启即完成更新。",
        [nameof(BannerReadyTitle)] = "更新已就绪",
        [nameof(BannerReadyDetail)] = "重启后即可使用 {0}。",
        [nameof(BannerDownloadingTitle)] = "正在下载 {0}…",
        [nameof(BannerRestartingTitle)] = "正在重启并应用更新…",
        [nameof(BannerUpgradedTitle)] = "已更新到 {0}",
        [nameof(BannerUpgradedDetail)] = "本次更新已生效，无需其他操作。",
        [nameof(BannerApplyFailedTitle)] = "上次更新未生效",
        [nameof(BannerApplyFailedDetail)] = "仍在运行当前版本。旧版本备份保留在 {0}，可手动恢复。",
        [nameof(BannerFailedDetail)] = "更新失败：{0}",
        [nameof(ActionUpdateNow)] = "立即更新",
        [nameof(ActionRestartNow)] = "立即重启并更新",
        [nameof(ActionLater)] = "稍后",
        [nameof(ActionDismiss)] = "知道了",
        [nameof(ActionCancelDownload)] = "取消下载",
        [nameof(ActionRevealBackup)] = "打开备份位置",
        // I-039 托盘菜单「检查更新」项（发现新版本后标题就地翻为 TrayUpdateAvailable）
        [nameof(TrayUpdateCheck)] = "检查更新",
        [nameof(TrayUpdateChecking)] = "检查中…",
        [nameof(TrayUpdateAvailable)] = "发现新版本 {0}",
        [nameof(ToastScanDone)] = "扫描完成",
        [nameof(ToastScanFailed)] = "扫描失败：数据表保持最近一次成功快照",

        // ── 启动错误窗（App.ShowStartupError，A-7）──
        [nameof(StartupErrorTitle)] = "Tokenmetry 启动失败",
        [nameof(StartupErrorExit)] = "退出",
        [nameof(StartupErrorBodyFormat)] = "本地数据初始化失败：{0}\n\n缓存库位置：{1}\n\n可删除该文件后重试——历史用量可由本地会话日志重新扫描采集。",

        // ── 总览页（OverviewView / OverviewViewModel）──
        [nameof(KpiTotalTokens)] = "总 Token 数",
        [nameof(KpiEstimatedCost)] = "估算成本",
        [nameof(KpiSessions)] = "会话数",
        [nameof(KpiCacheShare)] = "缓存读取占比",
        [nameof(KpiFootVsPrevious)] = "vs 上一周期",
        [nameof(KpiFootPriceEstimate)] = "按模型价格估算",
        [nameof(KpiFootAcrossAgents)] = "跨 Agent 汇总",
        [nameof(KpiFootCacheOfInput)] = "缓存读取 / 输入相关 Token",
        [nameof(LegendDaily)] = "按日汇总",
        [nameof(LegendInput)] = "输入",
        [nameof(LegendOutput)] = "输出",
        [nameof(LegendTotal)] = "总量",
        [nameof(LegendHourly)] = "按小时",
        [nameof(PanelTrend)] = "Token 使用趋势",
        [nameof(MetaByTotalTokens)] = "按 Token 总量",
        [nameof(PanelAgentDonut)] = "Agent 使用占比",
        [nameof(PanelDeviceShare)] = "设备使用占比",
        [nameof(ViewByDevice)] = "按设备看",
        [nameof(ViewByAgent)] = "按 Agent 看",
        [nameof(DeviceStaleOneFormat)] = "{0} 超过 24 小时未同步",
        [nameof(DeviceStaleManyFormat)] = "{0} 台设备超过 24 小时未同步",
        [nameof(ViewDetails)] = "查看详情 ↗",
        [nameof(PanelModelDistribution)] = "模型使用分布",
        [nameof(ThModel)] = "模型",
        [nameof(ThTokenCount)] = "Token 数",
        [nameof(ThShare)] = "占比",
        [nameof(NoData)] = "暂无数据",
        [nameof(MetaNormalizedAcrossSources)] = "跨来源归一化",
        [nameof(PanelTypeDonut)] = "Token 类型构成",
        [nameof(PanelProjectRanking)] = "项目 / 目录排行",
        [nameof(PanelCostTrend)] = "成本趋势",
        [nameof(MetaEstimateUsd)] = "估算值 · USD",
        [nameof(LoadErrorFormat)] = "加载失败：{0}",
        [nameof(Unknown)] = "未知",
        [nameof(OthersSegment)] = "其他",
        [nameof(TokenTypeInput)] = "输入(未缓存)",
        [nameof(TokenTypeOutput)] = "输出",
        [nameof(TokenTypeCache)] = "缓存相关",

        // ── 会话明细页（SessionsView / SessionsViewModel）──
        [nameof(SearchPlaceholder)] = "搜索会话标识、项目、模型或 Agent…",
        [nameof(SortByTokens)] = "按 Token 排序",
        [nameof(SortByCost)] = "按成本排序",
        [nameof(SortByRecent)] = "最近活动",
        [nameof(ThSession)] = "会话",
        [nameof(ThLastActivity)] = "最后活动",
        [nameof(NoMatchingSessions)] = "没有匹配的会话",
        [nameof(LoadMore)] = "加载更多",
        [nameof(CountTextFormat)] = "显示 {0} / {1} 条",
        [nameof(LoadMoreErrorFormat)] = "加载更多失败：{0}",
        [nameof(RelTimeNow)] = "刚刚",
        [nameof(RelTimeMinutesAgo)] = "{0} 分钟前",
        [nameof(RelTimeHoursAgo)] = "{0} 小时前",
        [nameof(RelTimeDaysAgo)] = "{0} 天前",

        // ── Agent 统计页（AgentsView / AgentsViewModel）──
        [nameof(MetaClickableForSessions)] = "可点击查看对应会话",
        [nameof(PanelAgentRanking)] = "Agent 排行",
        [nameof(ThSessionCount)] = "会话数",
        [nameof(ThInputTokens)] = "输入 Token",
        [nameof(ThOutputTokens)] = "输出 Token",
        [nameof(ThTotalTokens)] = "总 Token",
        [nameof(AgentKpiFootFormat)] = "{0} 会话 · {1}",
        [nameof(HostLocalCli)] = "本机 CLI",
        [nameof(HostSplitFormat)] = "{0} {1}%",

        // ── 模型统计页（ModelsView / ModelsViewModel）──
        [nameof(MetaMissingPriceUnknown)] = "价格缺失时成本应标记为未知，而非 0",
        [nameof(PanelModelDetails)] = "模型明细",
        [nameof(ThAssociatedAgents)] = "关联 Agent",
        [nameof(ThCacheRead)] = "缓存读取",
        [nameof(ThCost)] = "成本",
        [nameof(TooltipUnknownCostChip)] = "模型价格缺失，成本未知；不计入合计",
        [nameof(AssociatedAgentsMultiFormat)] = "{0} 等 {1} 个",
        [nameof(ProviderSingleFormat)] = "服务商：{0}",
        [nameof(ProviderMultiFormat)] = "服务商：{0} 个",
        [nameof(TotalsModelCountFormat)] = "合计（{0} 个模型）",
        [nameof(TotalsUnknownNoteFormat)] = "{0} 个模型成本未知（缺价）：其成本未计入合计，Token 已计入总量。",

        // ── 插件区块（Task 8：数据与计价页的安装/管理固定区块）──
        [nameof(PluginSectionTitle)] = "插件",
        [nameof(PluginSectionDescription)] = "安装数据源插件，让私有 Agent 的用量出现在现有视图里。插件是本地第三方代码，只从可信来源安装。",
        [nameof(PluginInstallButton)] = "安装插件…",
        [nameof(PluginInstallWarningTitle)] = "安装插件",
        [nameof(PluginInstallWarningBody)] = "这是本地第三方代码：它的运行权限与 Tokenmetry 相同，可以读取你的代码、日志、会话内容，也可能访问网络；官方无法验证其来源。只安装来自可信来源的插件。",
        [nameof(PluginInstallConfirm)] = "确认安装",
        [nameof(PluginInstallCancel)] = "取消",
        [nameof(PluginAuthorUnverifiedFormat)] = "作者：{0}（未验证）",
        [nameof(PluginEnabled)] = "已启用",
        [nameof(PluginDisabled)] = "已停用",
        [nameof(PluginEnableAction)] = "启用",
        [nameof(PluginDisableAction)] = "停用",
        [nameof(PluginUninstallAction)] = "卸载",
        [nameof(PluginUninstallConfirm)] = "卸载后将删除插件文件与插件缓存，历史统计数据仍会保留。确定要卸载吗？",
        [nameof(PluginVersionFormat)] = "版本 {0}",
        [nameof(PluginStatusUnscanned)] = "尚未扫描",
        [nameof(PluginStatusScanning)] = "正在扫描…",
        [nameof(PluginStatusOk)] = "已连接",
        [nameof(PluginStatusNoData)] = "未检出",
        [nameof(PluginStatusPartial)] = "部分数据",
        [nameof(PluginStatusError)] = "扫描失败",
        [nameof(PluginEmptyState)] = "尚未安装插件。插件是私有 Agent 的扩展入口：安装 .tkmplugin 包后，其数据会像内置 Agent 一样出现在统计里。",
        [nameof(PluginHostMissing)] = "插件宿主不可用（当前安装包未包含插件宿主），无法安装或运行插件。",
        [nameof(PluginInstallFailedFormat)] = "安装失败：{0}",
        [nameof(PluginDisplayNameChangedWarningFormat)] = "该插件的 Agent 名将从「{0}」改为「{1}」，历史数据会保留在「{0}」下。",
        [nameof(PluginUnsupportedApiVersionFormat)] = "插件 API 版本不受支持（当前支持版本 {0}）。",
        [nameof(PluginInvalidPackageFormat)] = "无效的插件包（校验未通过）",

        // ── 模型目录（I-035：价格 / 厂商 / 图标的唯一出处）──
        [nameof(CatalogPanelTitle)] = "模型目录",
        [nameof(CatalogPanelHint)] = "每个模型一个稳定 ID，价格、厂商、图标都挂在它上面；数据里出现过的模型名关联到这里（自动关联不上的在下面手动指定），统计与计价都按同一份目录走。改完即按新价格重算。",
        [nameof(CatalogOfficialPriceNote)] = "本工具仅按官方标准价估算：目录只收模型厂商的官方价（多店面以海外店为准），第三方渠道价不参与计价。非官方 Provider 价格不同时，在这里自建条目纠偏——可指定 Provider 前缀，让该价格只对那个渠道生效。",
        [nameof(ModelSearchPlaceholder)] = "搜索模型 ID / 显示名 / 厂商",
        [nameof(FilterChipBuiltin)] = "内置",
        [nameof(FilterChipRemote)] = "在线",
        [nameof(FilterChipUser)] = "自定义",
        [nameof(FilterChipOverridden)] = "已覆盖",
        [nameof(CatalogNoMatch)] = "没有匹配的条目",
        [nameof(CatalogEmpty)] = "目录为空（内置价格快照缺失）",
        [nameof(ThModelId)] = "模型 ID",
        [nameof(ThModelVendor)] = "厂商",
        [nameof(ThModelPrice)] = "单价（输入 / 输出）",
        [nameof(ThModelOrigin)] = "来源",
        [nameof(ThModelActions)] = "操作",
        [nameof(ModelPriceMissing)] = "未定价",
        [nameof(ModelOriginBuiltin)] = "内置",
        [nameof(ModelOriginRemote)] = "在线",
        [nameof(ModelOriginUser)] = "自定义",
        [nameof(ModelOverriddenBadge)] = "已改",
        [nameof(ModelFormCreate)] = "新增模型",
        [nameof(ModelFormEditFormat)] = "编辑：{0}",
        [nameof(ModelFormIdLabel)] = "模型 ID（自动转小写连字符）",
        [nameof(ModelFormScopeLabel)] = "Provider 前缀（可选）",
        [nameof(ModelFormScopeHint)] = "留空 = 对该模型的所有来源生效；填写如 openrouter/z-ai，则只对原始名为「该前缀/模型名」的用量行生效（按前缀整段精确匹配）。",
        [nameof(ModelFormVendorLabel)] = "厂商",
        [nameof(ModelFormDisplayNameLabel)] = "显示名（可选）",
        [nameof(ModelFormInputLabel)] = "输入价（USD / 百万 tokens）",
        [nameof(ModelFormOutputLabel)] = "输出价（USD / 百万 tokens）",
        [nameof(ModelFormCacheWriteLabel)] = "缓存写单价",
        [nameof(ModelFormCacheReadLabel)] = "缓存读单价",
        [nameof(ModelFormCancel)] = "取消",
        [nameof(ModelFormPriceHint)] = "价格可留空（只登记身份）；填则必须两项都填。缓存写 / 读按输入价 × 1.25 / × 0.1 推导。",
        [nameof(ModelFormSave)] = "保存",        [nameof(ModelFormReset)] = "清空",
        [nameof(ModelFormErrorIdInvalid)] = "模型 ID 无效：请用小写字母与数字，段间用连字符（如 glm-4-6）",
        [nameof(ModelFormErrorPricePair)] = "价格要么都填、要么都留空",
        [nameof(ModelFormErrorPriceNumber)] = "价格必须是非负数字",
        [nameof(ModelFormErrorCacheNeedsInputPair)] = "缓存价需与输入 / 输出价一起填写（缓存价按输入价体系推导）",
        [nameof(ModelFormAvatarLabel)] = "头像",
        [nameof(ModelFormAvatarHint)] = "点击头像可更换：自动按模型名识别，或从内置图标 / 字母 / 颜色 / 图片任选。",
        [nameof(AvatarPickerTitle)] = "设置头像",
        [nameof(AvatarModeAuto)] = "自动",
        [nameof(AvatarModeVendor)] = "内置图标",
        [nameof(AvatarModeLetter)] = "字母",
        [nameof(AvatarModeColor)] = "颜色",
        [nameof(AvatarModeImage)] = "图片",
        [nameof(AvatarModeAutoHint)] = "按模型 ID 自动识别厂商图标；识别不出的落通用问号兜底。",
        [nameof(AvatarModeVendorHint)] = "任选一个内置厂商图标，不做匹配校验——选错了也是你的头像。",
        [nameof(AvatarModeLetterHint)] = "单字母头像：只填 1 个字符（字母或汉字），显示面积太小放不下更多。",
        [nameof(AvatarLetterWatermark)] = "字",
        [nameof(AvatarModeColorHint)] = "纯色头像：从色盘选一种颜色。",
        [nameof(AvatarModeImageHint)] = "上传后自动居中裁方并压缩为 64×64 圆角 PNG（保存进本地 settings.json，不存会话内容）。",
        [nameof(AvatarUploadButton)] = "选择图片…",
        [nameof(AvatarImageClear)] = "移除图片",
        [nameof(AvatarUploadFailed)] = "图片解析失败：请换一张常见格式的图片（PNG / JPG 等）。",
        [nameof(AvatarPickerConfirm)] = "确定",
        [nameof(ModelEditButton)] = "编辑",
        [nameof(ModelRemoveButton)] = "移除覆盖",
        [nameof(ModelDeleteButton)] = "删除",
        [nameof(ToastRepricing)] = "已保存，正在按新价格重算…",

        // ── 项目统计页（ProjectsView）──
        [nameof(PanelProjectRankingShort)] = "项目排行",
        [nameof(ThAvgPerSession)] = "平均每会话",
        [nameof(ProjectRowOpenFolder)] = "在文件管理器中打开",
        [nameof(ProjectRowOpenTerminal)] = "在终端中打开",
        [nameof(ProjectRowOpenUnavailable)] = "无法打开：该项目没有可用的本地目录",
        [nameof(ProjectRowOpenInAppFormat)] = "在 {0} 中打开",
        [nameof(ProjectRowOpenTerminalNamedFormat)] = "在 {0} 中打开终端",
        [nameof(ToastExternalAppOpenFailedFormat)] = "无法用 {0} 打开项目目录",
        [nameof(ToastProjectPathMissing)] = "项目目录不存在或不在本机",
        [nameof(ToastProjectOpenFailed)] = "无法打开项目目录",
        [nameof(ToastTerminalUnavailable)] = "无法启动终端",

        // ── 时间分析页（TimeAnalysisView / TimeViewModel）──
        [nameof(MetaLocalTimePrecise)] = "本地时间 · 仅含带分钟级精度的会话",
        [nameof(PanelHourlyDistribution)] = "按小时分布",
        [nameof(MetaDailyTokenIntensity)] = "每日 Token 强度",
        [nameof(PanelActivityCalendar)] = "活跃日历",
        [nameof(HeatmapLegend)] = "颜色越浓表示当日 Token 越多；淡格为窗口内无数据日。悬停查看当日数值。",
        [nameof(PanelObservations)] = "时间维度建议观察项",
        [nameof(UnknownNoteFormat)] = "{0} 个会话缺少精确时间，未计入小时分布（占 {1}%）",
        [nameof(UnknownNoteTokensSuffix)] = "，涉及 {0} tokens 用量",
        [nameof(TimeObsPeakTitle)] = "高峰时段",
        [nameof(TimeObsPeakDesc)] = "比较小时级 Token 与成本（小时分布仅含带分钟级时间精度的会话），判断是否有长时间连续运行的 Agent。",
        [nameof(TimeObsSessionTitle)] = "会话长度",
        [nameof(TimeObsSessionDesc)] = "结合会话持续时长与 Token 总量判断效率，避免只用 Token 量。事实存储含会话首次 / 最晚活动时间（时长可推导），但部分来源为采集兜底时间戳，时长仅供参考。",
        [nameof(TimeObsBoundaryTitle)] = "数据边界",
        [nameof(TimeObsBoundaryDesc)] = "缺少精确事件时间的来源显示「未知」并不入小时分布（UTC 午夜 / 本地午夜锚定视为无精度），不伪造小时级分布；占比见小时分布图下标注。",
        // ── D-021 时间 KPI 行 + 星期分布（同源客户端聚合，零新查询）──
        [nameof(KpiPeakHour)] = "高峰时段",
        [nameof(KpiPeakDay)] = "最活跃日",
        [nameof(KpiDailyAverage)] = "日均 tokens",
        [nameof(KpiActiveDays)] = "活跃天数",
        [nameof(KpiPeakHourFootFormat)] = "占入桶 Token {0}",
        [nameof(KpiPeakDayFootFormat)] = "当日 {0} tokens",
        [nameof(KpiDailyAverageFootFormat)] = "按 {0} 个活跃日平均",
        [nameof(KpiActiveDaysFootWindowFormat)] = "窗口共 {0} 天",
        [nameof(KpiActiveDaysFootSinceFormat)] = "自 {0} 起",
        [nameof(PanelWeekdayDistribution)] = "星期分布",
        [nameof(WeekdayMetaFormat)] = "工作日 {0} · 周末 {1}",
        [nameof(WeekdayBasisFoot)] = "按日序列聚合，含无精确时间的会话——与活跃日历同口径，与仅含精确时间的小时分布不同。",
        [nameof(WeekdayMon)] = "周一",
        [nameof(WeekdayTue)] = "周二",
        [nameof(WeekdayWed)] = "周三",
        [nameof(WeekdayThu)] = "周四",
        [nameof(WeekdayFri)] = "周五",
        [nameof(WeekdaySat)] = "周六",
        [nameof(WeekdaySun)] = "周日",

        // ── 成本分析页（CostAnalysisView / CostViewModel）──
        [nameof(KpiTotalCost)] = "估算总成本",
        [nameof(KpiFootKnownCostOnly)] = "已知成本合计 · 未知不计入总额",
        [nameof(KpiInputCostShare)] = "输入成本占比",
        [nameof(KpiOutputCostShare)] = "输出成本占比",
        [nameof(KpiCacheReadShare)] = "缓存读取占比",
        [nameof(KpiCacheWriteShare)] = "缓存写占比",
        [nameof(KpiFootTokenShareBasis)] = "按 Token 构成展示，四项合计全部 Token · 成本按方向拆价口径待扩展",
        [nameof(KpiUnpriced)] = "待确认价格",
        [nameof(KpiFootUnpriced)] = "缺价模型数 · 成本不应默认为零 · 全局口径（自启动累计），不随筛选变化",
        [nameof(KpiFootUnpricedWhere)] = "在「数据与计价 → 模型目录」里给它定价，或把模型名关联到已有条目",
        [nameof(PanelCostBasis)] = "成本计算口径",
        [nameof(ThItem)] = "项目",
        [nameof(ThSuggestedDisplay)] = "建议展示",
        [nameof(ThCaveats)] = "注意事项",
        [nameof(UnpricedCountFormat)] = "{0} 个",
        [nameof(NoUnpricedModels)] = "无缺价模型",
        [nameof(UnknownCostPartialNoteFormat)] = "估算总成本为已知成本下限（${0}+）：存在未计价模型的成本未知，未计入总额（缺价模型见「待确认价格」）。",
        [nameof(UnknownCostAllNote)] = "当前范围成本全部未知：范围内用量的模型均缺价，成本未计入任何合计（绝不折 0）。",
        [nameof(CostBasisRealItem)] = "实际计费",
        [nameof(CostBasisRealStance)] = "优先",
        [nameof(CostBasisRealNote)] = "日志自带 costUSD 时直接采用（与 ccusage 计价优先级一致，对账证据见 docs/reconciliation）；仅在来源提供可靠计费数据时使用。",
        [nameof(CostBasisEstimateItem)] = "估算成本",
        [nameof(CostBasisEstimateStance)] = "模型价格表",
        [nameof(CostBasisEstimateNote)] = "按价格快照估算：用户覆盖 → models.dev 远程数据 → 内置快照三级回退；缓存输入（5m/1h）单独计价。金额为采集时按当次命中的价格来源计算，页面不另行折算。",
        [nameof(CostBasisUnknownItem)] = "未知成本",
        [nameof(CostBasisUnknownStance)] = "不计入总额或单独标注",
        [nameof(CostBasisUnknownNote)] = "价格缺失的模型保留「未知」，绝不折 0 混入合计；缺价清单见「待确认价格」，逐模型明细见模型统计页。",

        // ── 图表控件（TrendChart / Heatmap / DonutChart）──
        [nameof(NoUsageInRange)] = "该时间范围内没有用量记录",
        [nameof(HeatmapNoDataTooltip)] = "{0} · 无数据",
        [nameof(DonutCenterSubtitle)] = "总 Token",
        [nameof(ChartTipIn)] = "输入",
        [nameof(ChartTipOut)] = "输出",
        [nameof(ChartTipTotal)] = "总量",
        [nameof(ChartTipTokenUnit)] = "Token",
        [nameof(ChartTipNoDataZeroFilled)] = "无数据（补零）",
        [nameof(ChartTipCostUnknown)] = "成本未知",
        [nameof(ChartTipNoCostData)] = "无成本数据",
        [nameof(ChartTipSessionsFormat)] = "{0} 个会话",
        [nameof(ChartTipHourNotYet)] = "尚未到达",
        [nameof(AttributionSessionStart)] = "按会话开始时间归集",
        [nameof(AttributionRecordTimestamp)] = "按用量发生时间归集",
        [nameof(TrendUnattributedNoteFormat)] = "另有 {0} tokens 无分钟级时间戳，未计入小时分布",

        // ── 异常检测（DashboardViewModel → AnomalyDetected 事件 → 弹层 KPI 徽标；toast 通道 Q-016 删除）──
        [nameof(AnomalyCostSpikeFormat)] = "今日成本是过去 {0} 日均值的 {1:0.0} 倍",

        // ── Share poster ──
        [nameof(SharePosterTitle)] = "分享海报",
        [nameof(SharePosterEntryTooltip)] = "把当前筛选做成一张可分享的海报",
        [nameof(SharePosterStyle)] = "样式",
        [nameof(SharePosterStyleTray)] = "信息卡",
        [nameof(SharePosterStyleOverview)] = "总览",
        [nameof(SharePosterStyleHeatmap)] = "打卡热力图",
        [nameof(SharePosterStyleRhythm)] = "时段节律",
        [nameof(SharePosterStyleMilestone)] = "里程碑",
        [nameof(SharePosterMilestonePortraitOnly)] = "里程碑样式固定竖版：叙事版式为竖幅社交场景设计。",
        [nameof(SharePosterMilestoneStreak)] = "最长连续",
        [nameof(SharePosterMilestoneStreakFormat)] = "{0} 天",
        [nameof(SharePosterMilestoneTopModel)] = "最常用模型",
        [nameof(SharePosterUsageReport)] = "用量报告",
        [nameof(SharePosterMilestoneExactFormat)] = "{0} tokens",
        [nameof(SharePosterMilestoneModelCountFormat)] = "{0} tokens · 占总量 {1}",
        [nameof(SharePosterLayout)] = "版式",
        [nameof(SharePosterLayoutPortrait)] = "竖版",
        [nameof(SharePosterLayoutLandscape)] = "横版",
        [nameof(SharePosterTheme)] = "主题",
        [nameof(SharePosterThemeApp)] = "跟随应用",
        [nameof(SharePosterThemeDark)] = "夜间",
        [nameof(SharePosterThemeLight)] = "日间",
        [nameof(SharePosterMask)] = "项目名",
        [nameof(SharePosterMaskOff)] = "显示",
        [nameof(SharePosterMaskPartial)] = "局部雾化",
        [nameof(SharePosterMaskFull)] = "全部雾化",
        [nameof(SharePosterMaskHint)] = "「显示」会把项目名原样印在海报上，发出去之前请确认；雾化只是把文字虚化，不会替换成占位符。",
        [nameof(SharePosterTrayPortraitOnly)] = "信息卡样式固定竖版：横置需要重排信息流。",
        [nameof(SharePosterHeatmapLandscapeOnly)] = "打卡热力图样式固定横版：周列格子在竖版下会缩到不可读。",
        [nameof(SharePosterRhythmLandscapeOnly)] = "时段节律样式固定横版：24 小时列在竖版下会挤到不可读。",
        [nameof(SharePosterRhythmPeakFormat)] = "高峰：{0} {1} · {2}",
        [nameof(SharePosterHeatLess)] = "少",
        [nameof(SharePosterHeatMore)] = "多",
        [nameof(SharePosterHeatCaption)] = "每格是一天，颜色越深表示当天 Token 用量越多；更浅的空格在时间范围外",
        [nameof(SharePosterRhythmCaption)] = "每格是星期几的某个小时，颜色越深表示该时段 Token 用量越多",
        [nameof(SharePosterHeatActiveDays)] = "活跃天数",
        [nameof(SharePosterCopy)] = "复制到剪贴板",
        [nameof(SharePosterCopied)] = "已复制到剪贴板",
        [nameof(SharePosterCopyFailed)] = "当前系统不支持复制图片，请改用「保存为文件」",
        [nameof(SharePosterSave)] = "保存为文件",
        [nameof(SharePosterSavedFormat)] = "已保存：{0}",
        [nameof(SharePosterSaveFailedFormat)] = "保存失败：{0}",
        [nameof(SharePosterOpenFailedFormat)] = "打不开分享海报：{0}",
        [nameof(SharePosterDayCountFormat)] = "{0} 个有记录的天",
        [nameof(SharePosterCopyFailedFormat)] = "复制失败：{0}",
        [nameof(SharePosterSettingsTitle)] = "分享海报",
        [nameof(SharePosterSettingsHint)] = "海报继承顶部栏的当前筛选；这里决定生成对话框的默认选项，对话框里的选择会记为下次的默认。",
        [nameof(SharePosterDefaultLayout)] = "默认版式",
        [nameof(SharePosterDefaultTheme)] = "默认主题",
        [nameof(SharePosterDefaultMask)] = "默认雾化",
        [nameof(SharePosterTrayAgents)] = "主要 Agent",
        [nameof(SharePosterTrayModels)] = "模型用量",
        [nameof(SharePosterTrayByTokens)] = "按 Token",
        [nameof(SharePosterUpdating)] = "更新中…",
        [nameof(SharePosterUpdateFailedFormat)] = "数据刷新失败：{0}",
        [nameof(SharePosterStyleOptions)] = "海报选项",
        [nameof(SharePosterMargin)] = "页边距",

        // ── I-CALC 模型计价器（独立工具：托盘 / macOS Tools 菜单入口，不进统计页签）──
        [nameof(ToolsMenuTitle)] = "工具",
        [nameof(TrayPriceCalculator)] = "模型计价器",
        [nameof(PriceCalculatorTitle)] = "模型计价器",
        [nameof(PriceCalculatorModelLabel)] = "模型",
        [nameof(PriceCalculatorModelWatermark)] = "输入关键字筛选，如 glm-5.3-flash",
        [nameof(PriceCalculatorPerMillionNote)] = "USD / 百万 tokens",
        [nameof(PriceCalculatorManualPrices)] = "手动填价",
        [nameof(PriceCalculatorManualInput)] = "输入价",
        [nameof(PriceCalculatorManualCacheRead)] = "缓存读价",
        [nameof(PriceCalculatorManualOutput)] = "输出价",
        [nameof(PriceCalculatorManualRequired)] = "必填",
        [nameof(PriceCalculatorManualOptional)] = "选填，缺省按输入价 × 0.1",
        [nameof(PriceCalculatorInputTokens)] = "输入 tokens",
        [nameof(PriceCalculatorCacheHitRate)] = "缓存命中率（%）",
        [nameof(PriceCalculatorOutputTokens)] = "输出 tokens",
        [nameof(PriceCalculatorInputWatermark)] = "如 20亿 / 2e9",
        [nameof(PriceCalculatorRateWatermark)] = "如 80",
        [nameof(PriceCalculatorOutputWatermark)] = "如 500万",
        [nameof(PriceCalculatorBreakdownTitle)] = "费用明细",
        [nameof(PriceCalculatorCacheRead)] = "缓存读",
        [nameof(PriceCalculatorFreshInput)] = "输入（未命中）",
        [nameof(PriceCalculatorOutput)] = "输出",
        [nameof(PriceCalculatorTotal)] = "合计",
        [nameof(PriceCalculatorBlended)] = "折合每百万 tokens",
        [nameof(PriceCalculatorNoPriceHint)] = "该模型暂无价格数据，可勾选手动填价",
        [nameof(PriceCalculatorInvalidNumber)] = "有无法识别的数值，已暂停计算",
        [nameof(PriceCalculatorUnitPriceTitle)] = "单价",
        [nameof(PriceCalculatorUsageTitle)] = "用量",
        [nameof(PriceCalculatorModeDetail)] = "分项填写",
        [nameof(PriceCalculatorModeRatio)] = "总量 + 配比",
        [nameof(PriceCalculatorCacheWritePrice)] = "缓存写价",
        [nameof(PriceCalculatorCacheWriteTokens)] = "缓存写 tokens",
        [nameof(PriceCalculatorCacheWrite)] = "缓存写",
        [nameof(PriceCalculatorManualCacheWriteOptional)] = "选填，缺省按输入价 × 1.25",
        [nameof(PriceCalculatorRatioTotal)] = "总 tokens",
        [nameof(PriceCalculatorRatioPreset)] = "配比预设",
        [nameof(PriceCalculatorSavePreset)] = "＋ 保存当前配比",
        [nameof(PriceCalculatorPresetNameWatermark)] = "预设名称，如：日常编码",
        [nameof(PriceCalculatorSave)] = "保存",
        [nameof(PriceCalculatorCancel)] = "取消",
        [nameof(PriceCalculatorDeletePreset)] = "删除预设",
        [nameof(PriceCalculatorPresetCustomTag)] = "自定义",
        [nameof(PriceCalculatorRatioSum)] = "配比合计",
        [nameof(PriceCalculatorRatioNormalizeNote)] = "· 将按占比归一",
        [nameof(PriceCalculatorFillTo100)] = "一键补足到 100%",
        [nameof(PriceCalculatorHitSplitFormat)] = "命中 {0} / 未命中 {1}",
        [nameof(PriceCalculatorTotalTokensFormat)] = "共 {0} tokens",
        [nameof(PriceCalculatorEmptyTitle)] = "尚无估算",
        [nameof(PriceCalculatorEmptyHint)] = "选择模型或手动填价后，这里显示费用明细",
        [nameof(PriceCalculatorCopy)] = "复制估算",
        [nameof(PriceCalculatorCopied)] = "已复制",
        [nameof(PriceCalculatorPresetSaved)] = "已保存",
        [nameof(PriceCalculatorPresetOverwritten)] = "已覆盖同名预设",
        [nameof(PriceCalculatorInputIncludesHint)] = "含命中与未命中",
        [nameof(PriceCalculatorFirstRequestHint)] = "首次请求写入",
        [nameof(PriceCalculatorOutputGeneratedHint)] = "模型生成",
        [nameof(PriceCalculatorFieldInvalid)] = "数值无法识别",
        [nameof(PriceCalculatorPresetChat)] = "对话（短）",
        [nameof(PriceCalculatorPresetCode)] = "编程（长会话）",
        [nameof(PriceCalculatorPresetDoc)] = "文档分析",
    };

    private static readonly Dictionary<string, string> En = new()
    {
        [nameof(NavOverview)] = "Overview",
        [nameof(NavSessions)] = "Sessions",
        [nameof(NavAgents)] = "Agents",
        [nameof(NavModels)] = "Models",
        [nameof(NavProjects)] = "Projects",
        [nameof(NavTime)] = "Time",
        [nameof(NavCost)] = "Cost",
        [nameof(NavDataPricing)] = "Data & pricing",
        [nameof(NavSettings)] = "Settings",
        [nameof(OverviewTitle)] = "Token usage overview",
        [nameof(OverviewSubtitle)] = "Usage, cost and workload across agents, in one place",
        [nameof(SessionsTitle)] = "Session details",
        [nameof(SessionsSubtitle)] = "Drill down to individual agent sessions with search and combined filters",
        [nameof(AgentsTitle)] = "Agent statistics",
        [nameof(AgentsSubtitle)] = "Compare usage intensity, cost and session size across tools",
        [nameof(ModelsTitle)] = "Model statistics",
        [nameof(ModelsSubtitle)] = "Usage and cost per model — price differences stay visible, not hidden in totals",
        [nameof(ProjectsTitle)] = "Project statistics",
        [nameof(ProjectsSubtitle)] = "Aggregated by working directory to see which codebases or tasks consume tokens",
        [nameof(TimeTitle)] = "Time analysis",
        [nameof(TimeSubtitle)] = "Spot peak hours, working-time distribution and long sessions",
        [nameof(CostTitle)] = "Cost analysis",
        [nameof(CostSubtitle)] = "Separate real billing, price-table estimates and unpriced data",
        [nameof(DataPricingTitle)] = "Data & pricing",
        [nameof(DataPricingSubtitle)] = "Source adapters, deduplication and transparent methodology are what make cross-agent stats trustworthy",
        [nameof(SettingsTitle)] = "Settings",
        [nameof(SettingsSubtitle)] = "Theme, language and refresh preferences; every change applies and saves automatically",

        [nameof(TopbarTimeRange)] = "Range",
        [nameof(TopbarAgent)] = "Agent",
        [nameof(TopbarModel)] = "Model",
        [nameof(TopbarProject)] = "Project",
        [nameof(TopbarDevice)] = "Device",
        [nameof(TopbarHost)] = "Host",
        [nameof(TopbarFilters)] = "Filters",
        [nameof(TopbarFilterReset)] = "Reset all",
        [nameof(TopbarFilterClearTooltipFormat)] = "Clear {0} filter: {1}",
        [nameof(AllHosts)] = "All hosts",
        [nameof(StatusStarting)] = "Starting…",
        [nameof(StatusScanning)] = "Scanning local data…",
        [nameof(StatusNoLocalData)] = "No local data found",
        [nameof(StatusSourceError)] = "Data source error (refresh failed this round)",
        [nameof(StatusReady)] = "Local data source ready",
        [nameof(NotRefreshedYet)] = "Not refreshed yet",
        [nameof(LastUpdatedFormat)] = "Updated {0:HH:mm}",
        [nameof(TooltipRefreshNow)] = "Refresh local data now",

        // ── First-run initialization overlay (MainWindow.axaml + MainWindowViewModel) ──
        [nameof(InitializingTitle)] = "Initializing data…",
        [nameof(InitializingSubtitle)] = "Scanning local agent session logs on first launch; data will appear automatically — no manual refresh needed",

        [nameof(LabelModels)] = "Models",
        [nameof(LabelProjectDir)] = "Project / directory",
        [nameof(DetailClose)] = "Close",
        [nameof(DetailFirstActivity)] = "First activity",
        [nameof(DetailCacheWrite)] = "Cache write",
        [nameof(DetailCacheWrite5m)] = "of which 5-min cache",
        [nameof(DetailCacheWrite1h)] = "of which 1-hour cache",

        [nameof(TimeRangeToday)] = "Today",
        [nameof(TimeRangeYesterday)] = "Yesterday",
        [nameof(TimeRangeThisWeek)] = "This week",
        [nameof(TimeRangeLastWeek)] = "Last week",
        [nameof(TimeRangeThisMonth)] = "This month",
        [nameof(TimeRangeLastMonth)] = "Last month",
        [nameof(TimeRangeRollingDays)] = "Last {0} days",
        [nameof(TimeRangeAll)] = "All time",
        [nameof(TimeRangeCustom)] = "Custom",
        [nameof(TimeRangeCustomDates)] = "Custom dates",
        [nameof(TimeRangeCustomEntry)] = "Custom range…",
        [nameof(TimeRangeCustomPanelTitle)] = "Custom date range",
        [nameof(TimeRangeCustomBack)] = "Back",
        [nameof(TimeRangeCustomFrom)] = "Start date",
        [nameof(TimeRangeCustomTo)] = "End date",
        [nameof(TimeRangeCustomDateFormatHint)] = "Format: yyyy-MM-dd",
        [nameof(TimeRangeCustomInvalidDate)] = "Invalid date. Use yyyy-MM-dd",
        [nameof(TimeRangeCustomStartAfterEnd)] = "Start date can't be after end date",
        [nameof(TimeRangeCustomSummaryFormat)] = "{0} – {1}",
        [nameof(TimeRangeCustomDaysFormat)] = "{0} days",
        [nameof(TimeRangeCustomApply)] = "Apply",
        [nameof(TimeRangeCustomCancel)] = "Cancel",
        [nameof(TimeRangeTimelineName)] = "Usage density timeline",
        [nameof(TimeRangeTimelineHelp)] = "Drag the left and right handles to choose start and end dates; use ←/→ to adjust the start date and Shift+←/→ to adjust the end date",
        [nameof(TimeRangeTimelineLoading)] = "Loading usage density…",
        [nameof(TimeRangeTimelineEmpty)] = "No data available for the current filters",
        [nameof(TimeRangePresetsSection)] = "My presets",
        [nameof(TimeRangeAddPreset)] = "Add preset",
        [nameof(TimeRangeQuickSpanFormat)] = "+{0}",
        [nameof(TimeRangeQuickSpanHelpFormat)] = "Set the end date to {0} days after the start date (inclusive)",
        [nameof(TimeRangeCalendarHelp)] = "Arrow keys move between dates; Enter or Space selects the start and end dates; PageUp/PageDown move by two months",
        [nameof(TimeRangeCalendarPreviousMonths)] = "Previous month",
        [nameof(TimeRangeCalendarNextMonths)] = "Next month",
        [nameof(TimePresetDaysLabel)] = "Days",
        [nameof(TimePresetDelete)] = "Delete this preset",
        [nameof(TimePresetErrorInvalid)] = "Parameters out of range",
        [nameof(TimePresetErrorDays)] = "Days must be between 2 and 365",
        [nameof(TimePresetErrorLimit)] = "Up to {0} presets",
        [nameof(TimePresetErrorDuplicate)] = "Duplicate of an existing range",
        [nameof(TimePresetManage)] = "Manage presets",
        [nameof(TimePresetManagerTitle)] = "Manage time presets",
        [nameof(TimePresetNameLabel)] = "Name",
        [nameof(TimePresetNameWatermark)] = "Optional, e.g. Sprint",
        [nameof(TimePresetRangeLabel)] = "Range",
        [nameof(TimePresetRangeRollingN)] = "Last N days",
        [nameof(TimePresetPreviewLabel)] = "Date preview",
        [nameof(TimePresetSaveAction)] = "Save",
        [nameof(TimePresetDoneAction)] = "Done",
        [nameof(TimePresetDeleteConfirm)] = "Click again to delete",
        [nameof(TimePresetErrorBuiltIn)] = "This range is already built in",
        [nameof(TimePresetErrorNameTaken)] = "Name already in use",
        [nameof(TimePresetEmpty)] = "No presets yet",
        [nameof(AllAgents)] = "All agents",
        [nameof(AllDevices)] = "All devices",
        [nameof(SyncTitle)] = "Cross-device sync",
        [nameof(SyncEnable)] = "Enable sync",
        [nameof(SyncDisable)] = "Disable sync",
        [nameof(SyncModeOfficial)] = "Official instance",
        [nameof(SyncModeSelfHosted)] = "Self-hosted relay",
        [nameof(SyncOfficialUnavailableHint)] = "The official instance is not open yet. Deploy your own relay server and connect through “Self-hosted relay”.",
        [nameof(SyncEndpoint)] = "Server address",
        [nameof(SyncToken)] = "Access token",
        [nameof(SyncConnection)] = "Connection",
        [nameof(SyncShowToken)] = "Show token",
        [nameof(SyncHideToken)] = "Hide token",
        [nameof(SyncLoginGitHub)] = "Sign in with GitHub",
        [nameof(SyncDeviceName)] = "Device name",
        [nameof(SyncDevices)] = "Devices",
        [nameof(SyncRename)] = "Rename",
        [nameof(SyncRemove)] = "Remove",
        [nameof(SyncRemoveConfirmTitle)] = "Remove device",
        [nameof(SyncNow)] = "Sync now",
        [nameof(SyncLastSync)] = "Last sync",
        [nameof(SyncStatusIdle)] = "Ready",
        [nameof(SyncStatusSyncing)] = "Syncing…",
        [nameof(SyncStatusError)] = "Sync failed",
        [nameof(ThisDevice)] = "This device",
        [nameof(SyncRemoveConfirmMessage)] = "Removing a device deletes its usage rows from the account; other devices purge its local copy on their next sync.",
        [nameof(SyncDisabledHint)] = "Nothing is uploaded and no sign-in happens by default. Once enabled, aggregated usage from your devices converges on the relay you choose, and every machine sees the union of the whole account (aggregated facts only — never prompts or code).",
        [nameof(SyncCredentialsRequired)] = "Enter both the server address and access token before enabling sync.",
        [nameof(SyncRelayVersion)] = "Relay version",
        [nameof(SyncRelayVersionUnknown)] = "Unknown",
        [nameof(SyncRelayVersionOutdatedWarning)] = "The relay is outdated; cross-device data may be duplicated or missing. Upgrade the relay and sync again.",
        [nameof(SyncRelayVersionUnknownWarning)] = "The relay did not report a version and may be outdated; cross-device data may be duplicated or missing.",
        [nameof(SyncRelayVersionNewerWarning)] = "The relay is newer than this app. Update the app to get the full sync capability.",
        [nameof(SyncCopyRelayUpgradeCommand)] = "Copy upgrade command",
        [nameof(SyncRelayUpgradeDocs)] = "View upgrade docs",
        [nameof(SyncRelaySnapshotRejected)] = "The relay is outdated and rejected the full snapshot; pushing is paused and resumes automatically after the relay is upgraded.",
        [nameof(SettingsSyncSection)] = "Sync app settings",
        [nameof(SettingsSyncHint)] = "Only appearance (palette and light/dark), interface language, poster defaults, custom time presets and calculator ratio presets are synced. Autostart, close behavior, refresh interval, logging and model pricing always stay on this device.",
        [nameof(SettingsSyncConflictTitle)] = "Confirm the first sync",
        [nameof(SettingsSyncConflictBody)] = "Another device's settings are already in the cloud and differ from this device. Choose which one wins; you can also keep this device's settings out of sync.",
        [nameof(SettingsSyncConflictUseRemote)] = "Use cloud settings",
        [nameof(SettingsSyncConflictUseLocal)] = "Keep this device's settings",
        [nameof(SettingsSyncConflictKeepLocal)] = "Don't sync this device",
        [nameof(LeaderboardSection)] = "Leaderboard",
        [nameof(LeaderboardOptIn)] = "Show my account on the leaderboard",
        [nameof(LeaderboardOptInHint)] = "Only account-level token and cost aggregates are shared; turning off removes you and deletes the server-side aggregates.",
        [nameof(LeaderboardDisplayName)] = "Display name",
        [nameof(LeaderboardSave)] = "Save",
        [nameof(LeaderboardViewOnWeb)] = "View on the web",
        [nameof(AllModels)] = "All models",
        [nameof(AllProjects)] = "All projects",

        [nameof(TrayTooltip)] = "Tokenmetry — token cost monitor",
        [nameof(TrayTodaySummaryFormat)] = "Today: {0} tok, cost {1}, cache hit {2}",
        [nameof(TrayTodayNoData)] = "Today: — (no data yet)",
        [nameof(TrayOpenWindow)] = "Open window",
        [nameof(TrayRefreshNow)] = "Refresh now",
        [nameof(TraySettings)] = "Settings",
        [nameof(TrayExit)] = "Quit",
        [nameof(FirstCloseDialogTitle)] = "Quit Tokenmetry?",
        [nameof(FirstCloseDialogBody)] = "Choose “Minimize to tray”: the app keeps running in the system tray after the window closes, background refresh continues, and the window can be reopened from the tray anytime. Choose “Quit now”: the app exits completely. You can change this behavior later in Settings.",
        [nameof(FirstCloseExitButton)] = "Quit now",
        [nameof(FirstCloseTrayButton)] = "Minimize to tray",

        // ── 状态栏快捷信息窗（D-015）──
        [nameof(PopoverLiveIdle)] = "Live",
        [nameof(PopoverLiveActive)] = "Working",
        [nameof(PopoverScanning)] = "Scanning…",
        [nameof(PopoverTodayTokens)] = "Today's tokens",
        [nameof(PopoverTodayTokensCap)] = "Across all agents",
        [nameof(PopoverCacheHit)] = "Cache hit",
        [nameof(PopoverCacheCaption)] = "cache read",
        [nameof(PopoverSegCache)] = "Cache",
        [nameof(PopoverTopAgents)] = "Top agents",
        [nameof(PopoverTopModels)] = "Top models",
        [nameof(PopoverRecentSessions)] = "Recent sessions →",
        [nameof(PopoverOpenStats)] = "Open full stats →",
        [nameof(PopoverActiveBannerTitleFormat)] = "{0} is working",
        [nameof(PopoverActiveBannerTitle)] = "Working now",
        [nameof(PopoverActiveBannerSubtitleFormat)] = "Current rate {0} · from refresh delta",
        [nameof(PopoverRowRateFormat)] = "Now {0}",
        [nameof(PopoverRowLastActiveFormat)] = "Last activity {0:HH:mm}",
        [nameof(PopoverCostWarnBadgeFormat)] = "↑{0:0.0}× avg",
        [nameof(PopoverCostWarnBadge)] = "Cost anomaly",

        [nameof(SourcesPanelTitle)] = "Recognized data sources",
        [nameof(ThSource)] = "Source",
        [nameof(ThStatus)] = "Status",
        [nameof(ThLastScan)] = "Last scan",
        [nameof(ThRecords)] = "Records",
        [nameof(SourceMetaIdle)] = "Status and record counts come from the last ingestion scan · counts are cumulative",
        [nameof(SourceMetaScanning)] = "Scanning… (source by source; everything refreshes when done)",
        [nameof(SourceMetaScanFailed)] = "Last scan did not finish — the table below is the most recent successful snapshot and may lag behind",
        [nameof(StatusInProgressFormat)] = "● Processing {0}/{1}",
        [nameof(ScanIdle)] = "Rescan (all sources)",
        [nameof(ScanRunning)] = "Scanning…",
        [nameof(StatusOk)] = "● Connected",
        [nameof(StatusPartial)] = "● Partial data",
        [nameof(StatusNoData)] = "● No data",
        [nameof(StatusError)] = "● Scan failed (skipped this round)",
        [nameof(StatusNotScanned)] = "● Not scanned yet",
        [nameof(CaliberTitle)] = "Methodology",
        [nameof(BadgeAlways)] = "Always on",
        [nameof(BadgeNotProvided)] = "Not offered",
        [nameof(CaliberDedupText)] = "Deduplicate by agent + session ID",
        [nameof(CaliberDedupNote)] = "Message-level dedup and idempotent upsert of session facts by agent + session_id — built into the ingestion pipeline",
        [nameof(CaliberSplitText)] = "Split input, output, cache read and cache write",
        [nameof(CaliberSplitNote)] = "Unified records and the facts store always split tokens into these four directions",
        [nameof(CaliberUnknownPriceText)] = "Unknown model prices show as “unknown”",
        [nameof(CaliberUnknownPriceNote)] = "Models without pricing are explicitly marked unknown and never folded into 0 (unknown-cost discipline)",
        [nameof(CaliberMergeText)] = "Auto-merge suspected same tasks across agents (use with care)",
        [nameof(CaliberMergeNote)] = "Cross-agent task merging is not implemented; the prototype toggle was dropped rather than ship a switch with no effect",
        [nameof(CaliberLocalOnlyText)] = "All raw records are processed locally by default",
        [nameof(CaliberLocalOnlyNote)] = "Adapters read local logs and ledgers directly; only the model price table is fetched online — raw records never leave this machine",
        [nameof(AliasPanelTitle)] = "Model aggregation (aliases)",
        [nameof(AliasPanelHint)] = "Sources name the same model differently (case, vendor prefixes, aliases — GLM-5.3-Flash / glm-5.3-flash / ark/glm-5.3-flash). Mapping a raw model name (exact match, as it appears in local data) to a canonical name merges them into one row in model statistics and distribution; reopen a statistics page to see the new mapping.",
        [nameof(AliasEmpty)] = "No mapping rules yet",
        [nameof(AliasSourceLabel)] = "Raw model name",
        [nameof(AliasTargetLabel)] = "Canonical name (display name)",
        [nameof(AliasSourcePlaceholder)] = "Type freely or pick a candidate, e.g. ark/glm-5.3-flash",
        [nameof(AliasTargetPlaceholder)] = "e.g. glm-5.3-flash",
        [nameof(AliasAdd)] = "＋ Add mapping",
        [nameof(AliasRemove)] = "Remove",
        [nameof(AliasErrorRequired)] = "Both the raw name and the canonical name are required",
        [nameof(AliasErrorSame)] = "Raw name and canonical name are identical — no mapping needed",
        [nameof(AliasErrorTargetUnknown)] = "The target model is not in the catalog — pick an existing model ID from the candidates",
        [nameof(AliasCandidatesHint)] = "Candidates come from model names seen in local data (ordered by usage); you can also type any string to pre-map a name that has not appeared yet.",
        [nameof(ModelRowAddModel)] = "Add this model…",
        [nameof(ModelRowAddMapping)] = "Add mapping…",
        [nameof(AppearanceTitle)] = "Appearance & general",
        [nameof(LabelTheme)] = "Theme",
        [nameof(ThemeLight)] = "Light",
        [nameof(ThemeDark)] = "Dark",
        [nameof(ThemeSystem)] = "Follow system",
        [nameof(ThemeHint)] = "Applies and saves automatically (kept across restarts).",
        [nameof(ThemePaletteDefault)] = "Default",
        [nameof(ThemeModeLabel)] = "Mode",
        [nameof(ThemeModeHint)] = "Light, dark, or follow system; dark-only palettes stay in dark mode.",
        [nameof(ThemeOnlyLightBadge)] = "Light only",
        [nameof(ThemeOnlyDarkBadge)] = "Dark only",
        [nameof(ThemeOnlyLightNote)] = "{0} comes in light only",
        [nameof(ThemeOnlyDarkNote)] = "{0} comes in dark only",
        [nameof(LabelLanguage)] = "Language",
        [nameof(LanguageSystem)] = "Follow system",
        [nameof(LanguageZh)] = "简体中文",
        [nameof(LanguageZhHant)] = "繁體中文",
        [nameof(LanguageEn)] = "English",
        [nameof(LanguageJa)] = "日本語",
        [nameof(LanguageKo)] = "한국어",
        [nameof(LanguagePtBr)] = "Português (Brasil)",
        [nameof(LanguageRu)] = "Русский",
        [nameof(LanguageEs)] = "Español",
        [nameof(LanguageDe)] = "Deutsch",
        [nameof(LanguageFr)] = "Français",
        [nameof(LanguageHint)] = "Applies and saves automatically (kept across restarts).",
        [nameof(LabelRefreshInterval)] = "Refresh interval (minutes)",
        [nameof(RefreshIntervalMustBeNumber)] = "Refresh interval must be a number",
        [nameof(RefreshIntervalOutOfRange)] = "Refresh interval must be between 1 and 1440 minutes (current value kept)",
        [nameof(RefreshHint)] = "Saved automatically; takes effect the next time the background refresh service starts.",
        [nameof(CheckMinimizeToTrayOnClose)] = "Minimize to the system tray on close",
        [nameof(CheckMinimizeToTrayOnCloseHint)] = "After closing, the app keeps running in the tray with scheduled refresh; quit via the tray menu. When off, the close button exits the app.",
        [nameof(CheckAutoStartOnBoot)] = "Launch at login",
        [nameof(CheckAutoStartOnBootHint)] = "Start Tokenmetry automatically when you log in; it stays in the tray without opening the main window (reopen it from the tray icon). Turn off to stop launching at login.",
        [nameof(LocalPathsTitle)] = "Local paths",
        [nameof(LabelCacheDb)] = "Cache database",
        [nameof(LabelSettingsFile)] = "Settings file",
        [nameof(SettingsOpenDataFolder)] = "Show in file manager",
        [nameof(SettingsOpenLogFolder)] = "Open log folder",
        [nameof(LabelLogFile)] = "Ingestion log",
        [nameof(CheckFileLogging)] = "Write ingestion log (recommended)",
        [nameof(CheckFileLoggingHint)] = "Write scan progress, per-source timings and parse failures to a local log file (paths / counts / timings / exceptions only — never session content), so stuck or no-data problems can be pinpointed from the log. Turn off to stop writing any log files.",
        [nameof(AboutTitle)] = "About",
        [nameof(LabelCurrentVersion)] = "Version",
        [nameof(LabelCopyright)] = "Copyright",
        [nameof(LabelLicense)] = "License",
        [nameof(LabelRepository)] = "Repository",
        [nameof(AboutWarrantyHint)] = "This program comes with no warranty; it is distributed under the terms of the GNU AGPL-3.0.",
        [nameof(AboutStarHint)] = "Enjoying the app? Leave the repo a free Star — costs nothing, makes the author happy for a long time, and keeps the maintenance going a few months longer.",
        [nameof(SettingsCheckUpdate)] = "Check for updates",
        [nameof(SettingsDownloadUpdate)] = "Download update",
        [nameof(SettingsOpenReleasePage)] = "Open the Release page",
        [nameof(UpdateChecking)] = "Checking…",
        [nameof(UpdateUpToDate)] = "Up to date ({0})",
        [nameof(UpdateAvailableFormat)] = "New version available: {0}",
        [nameof(UpdateCheckFailed)] = "Check failed: {0}",
        [nameof(UpdateDownloading)] = "Downloading…",
        [nameof(UpdateDownloadingPercent)] = "Downloading… {0}%",
        [nameof(UpdateDownloaded)] = "Saved to {0} and revealed in your file manager",
        [nameof(UpdateDownloadFailed)] = "Download failed: {0}",
        [nameof(AboutHint)] = "Updates download, verify (SHA-256) and stage locally; Restart swaps the files and reopens the app — no manual unzip. If the folder is not writable it falls back to download + reveal.",
        [nameof(AboutHintInstaller)] = "Installed copy: updates run as a silent in-place install — same path, same shortcuts, and the app restarts itself when done.",
        [nameof(UpdateInstalling)] = "Restarting to apply the update…",
        [nameof(BannerAvailableTitle)] = "New version {0} available",
        [nameof(BannerAvailableDetail)] = "You are on {0}. The update downloads and verifies first; a restart finishes it.",
        [nameof(BannerReadyTitle)] = "Update ready",
        [nameof(BannerReadyDetail)] = "Restart to start using {0}.",
        [nameof(BannerDownloadingTitle)] = "Downloading {0}…",
        [nameof(BannerRestartingTitle)] = "Restarting to apply the update…",
        [nameof(BannerUpgradedTitle)] = "Updated to {0}",
        [nameof(BannerUpgradedDetail)] = "The update is in effect — nothing else to do.",
        [nameof(BannerApplyFailedTitle)] = "Last update did not take effect",
        [nameof(BannerApplyFailedDetail)] = "Still running the current version. The previous version is backed up at {0}.",
        [nameof(BannerFailedDetail)] = "Update failed: {0}",
        [nameof(ActionUpdateNow)] = "Update now",
        [nameof(ActionRestartNow)] = "Restart and update",
        [nameof(ActionLater)] = "Later",
        [nameof(ActionDismiss)] = "Got it",
        [nameof(ActionCancelDownload)] = "Cancel download",
        [nameof(ActionRevealBackup)] = "Show backup",
        [nameof(TrayUpdateCheck)] = "Check for updates",
        [nameof(TrayUpdateChecking)] = "Checking…",
        [nameof(TrayUpdateAvailable)] = "New version available: {0}",
        [nameof(ToastScanDone)] = "Scan finished",
        [nameof(ToastScanFailed)] = "Scan failed: the table keeps the most recent successful snapshot",

        [nameof(StartupErrorTitle)] = "Tokenmetry failed to start",
        [nameof(StartupErrorExit)] = "Exit",
        [nameof(StartupErrorBodyFormat)] = "Local data initialization failed: {0}\n\nCache database location: {1}\n\nYou can delete that file and retry — historical usage will be re-scanned from local session logs.",

        [nameof(KpiTotalTokens)] = "Total tokens",
        [nameof(KpiEstimatedCost)] = "Estimated cost",
        [nameof(KpiSessions)] = "Sessions",
        [nameof(KpiCacheShare)] = "Cache-read share",
        [nameof(KpiFootVsPrevious)] = "vs previous period",
        [nameof(KpiFootPriceEstimate)] = "Estimated from model prices",
        [nameof(KpiFootAcrossAgents)] = "Aggregated across agents",
        [nameof(KpiFootCacheOfInput)] = "Cache reads / input-related tokens",
        [nameof(LegendDaily)] = "Daily",
        [nameof(LegendInput)] = "Input",
        [nameof(LegendOutput)] = "Output",
        [nameof(LegendTotal)] = "Total",
        [nameof(LegendHourly)] = "Hourly",
        [nameof(PanelTrend)] = "Token usage trend",
        [nameof(MetaByTotalTokens)] = "By total tokens",
        [nameof(PanelAgentDonut)] = "Agent share",
        [nameof(PanelDeviceShare)] = "Device share",
        [nameof(ViewByDevice)] = "By device",
        [nameof(ViewByAgent)] = "By agent",
        [nameof(DeviceStaleOneFormat)] = "{0} hasn't synced in over 24 hours",
        [nameof(DeviceStaleManyFormat)] = "{0} devices haven't synced in over 24 hours",
        [nameof(ViewDetails)] = "View details ↗",
        [nameof(PanelModelDistribution)] = "Model distribution",
        [nameof(ThModel)] = "Model",
        [nameof(ThTokenCount)] = "Tokens",
        [nameof(ThShare)] = "Share",
        [nameof(NoData)] = "No data",
        [nameof(MetaNormalizedAcrossSources)] = "Normalized across sources",
        [nameof(PanelTypeDonut)] = "Token type mix",
        [nameof(PanelProjectRanking)] = "Project / directory ranking",
        [nameof(PanelCostTrend)] = "Cost trend",
        [nameof(MetaEstimateUsd)] = "Estimate · USD",
        [nameof(LoadErrorFormat)] = "Failed to load: {0}",
        [nameof(Unknown)] = "Unknown",
        [nameof(OthersSegment)] = "Others",
        [nameof(TokenTypeInput)] = "Input (uncached)",
        [nameof(TokenTypeOutput)] = "Output",
        [nameof(TokenTypeCache)] = "Cache-related",

        [nameof(SearchPlaceholder)] = "Search by session id, project, model or agent…",
        [nameof(SortByTokens)] = "By tokens",
        [nameof(SortByCost)] = "By cost",
        [nameof(SortByRecent)] = "Recent activity",
        [nameof(ThSession)] = "Session",
        [nameof(ThLastActivity)] = "Last activity",
        [nameof(NoMatchingSessions)] = "No matching sessions",
        [nameof(LoadMore)] = "Load more",
        [nameof(CountTextFormat)] = "Showing {0} / {1}",
        [nameof(LoadMoreErrorFormat)] = "Failed to load more: {0}",
        [nameof(RelTimeNow)] = "just now",
        [nameof(RelTimeMinutesAgo)] = "{0} min ago",
        [nameof(RelTimeHoursAgo)] = "{0} h ago",
        [nameof(RelTimeDaysAgo)] = "{0} d ago",

        [nameof(MetaClickableForSessions)] = "Click a row to see its sessions",
        [nameof(PanelAgentRanking)] = "Agent ranking",
        [nameof(ThSessionCount)] = "Sessions",
        [nameof(ThInputTokens)] = "Input tok.",
        [nameof(ThOutputTokens)] = "Output tok.",
        [nameof(ThTotalTokens)] = "Total tok.",
        [nameof(AgentKpiFootFormat)] = "{0} sessions · {1}",
        [nameof(HostLocalCli)] = "Standalone CLI",
        [nameof(HostSplitFormat)] = "{0} {1}%",

        [nameof(MetaMissingPriceUnknown)] = "Missing prices show cost as unknown, not 0",
        [nameof(PanelModelDetails)] = "Model details",
        [nameof(ThAssociatedAgents)] = "Agents",
        [nameof(ThCacheRead)] = "Cache read",
        [nameof(ThCost)] = "Cost",
        [nameof(TooltipUnknownCostChip)] = "Model price missing — cost unknown; excluded from totals",
        [nameof(AssociatedAgentsMultiFormat)] = "{0} +{1} more",
        [nameof(ProviderSingleFormat)] = "Provider: {0}",
        [nameof(ProviderMultiFormat)] = "Providers: {0}",
        [nameof(TotalsModelCountFormat)] = "Total ({0} models)",
        [nameof(TotalsUnknownNoteFormat)] = "{0} models have unknown (unpriced) cost: excluded from the cost total, included in token totals.",

        [nameof(PanelProjectRankingShort)] = "Project ranking",
        [nameof(ThAvgPerSession)] = "Avg / session",
        [nameof(ProjectRowOpenFolder)] = "Open in file manager",
        [nameof(ProjectRowOpenTerminal)] = "Open in terminal",
        [nameof(ProjectRowOpenUnavailable)] = "Can't open: this project has no local folder",
        [nameof(ProjectRowOpenInAppFormat)] = "Open in {0}",
        [nameof(ProjectRowOpenTerminalNamedFormat)] = "Open a terminal in {0}",
        [nameof(ToastExternalAppOpenFailedFormat)] = "Could not open the project folder with {0}",
        [nameof(ToastProjectPathMissing)] = "The project folder is missing or not on this machine",
        [nameof(ToastProjectOpenFailed)] = "Could not open the project folder",
        [nameof(ToastTerminalUnavailable)] = "Could not start a terminal",

        [nameof(MetaLocalTimePrecise)] = "Local time · sessions with minute-level precision only",
        [nameof(PanelHourlyDistribution)] = "Hourly distribution",
        [nameof(MetaDailyTokenIntensity)] = "Daily token intensity",
        [nameof(PanelActivityCalendar)] = "Activity calendar",
        [nameof(HeatmapLegend)] = "Darker means more tokens that day; pale cells are days without data in the window. Hover for the value.",
        [nameof(PanelObservations)] = "Suggested time-dimension observations",
        [nameof(UnknownNoteFormat)] = "{0} sessions lack precise time and are excluded from the hourly distribution ({1}%)",
        [nameof(UnknownNoteTokensSuffix)] = ", involving {0} tokens of usage",
        [nameof(TimeObsPeakTitle)] = "Peak hours",
        [nameof(TimeObsPeakDesc)] = "Compare hourly tokens and cost (the hourly distribution only includes sessions with minute-level time precision) to spot agents that run for long stretches.",
        [nameof(TimeObsSessionTitle)] = "Session length",
        [nameof(TimeObsSessionDesc)] = "Judge efficiency by combining session duration with total tokens rather than token count alone. The facts store has first/last activity times (duration is derivable), but some sources fall back to ingestion timestamps — treat duration as approximate.",
        [nameof(TimeObsBoundaryTitle)] = "Data boundaries",
        [nameof(TimeObsBoundaryDesc)] = "Sources without precise event times show as “unknown” and are excluded from the hourly distribution (UTC-midnight / local-midnight anchoring counts as no precision) — no fabricated hourly distribution; see the note under the chart for the share.",
        // ── D-021 time KPI row + weekday distribution (client-side aggregation, no new queries) ──
        [nameof(KpiPeakHour)] = "Peak hour",
        [nameof(KpiPeakDay)] = "Busiest day",
        [nameof(KpiDailyAverage)] = "Daily average",
        [nameof(KpiActiveDays)] = "Active days",
        [nameof(KpiPeakHourFootFormat)] = "{0} of in-bucket tokens",
        [nameof(KpiPeakDayFootFormat)] = "{0} tokens that day",
        [nameof(KpiDailyAverageFootFormat)] = "Averaged over {0} active days",
        [nameof(KpiActiveDaysFootWindowFormat)] = "{0} days in the window",
        [nameof(KpiActiveDaysFootSinceFormat)] = "Since {0}",
        [nameof(PanelWeekdayDistribution)] = "Weekday distribution",
        [nameof(WeekdayMetaFormat)] = "Weekdays {0} · weekend {1}",
        [nameof(WeekdayBasisFoot)] = "Aggregated from the daily series, sessions without precise time included — same basis as the activity calendar, unlike the hourly distribution (precise time only).",
        [nameof(WeekdayMon)] = "Mon",
        [nameof(WeekdayTue)] = "Tue",
        [nameof(WeekdayWed)] = "Wed",
        [nameof(WeekdayThu)] = "Thu",
        [nameof(WeekdayFri)] = "Fri",
        [nameof(WeekdaySat)] = "Sat",
        [nameof(WeekdaySun)] = "Sun",

        [nameof(KpiTotalCost)] = "Estimated total cost",
        [nameof(KpiFootKnownCostOnly)] = "Sum of known cost · unknown cost excluded from totals",
        [nameof(KpiInputCostShare)] = "Input cost share",
        [nameof(KpiOutputCostShare)] = "Output cost share",
        [nameof(KpiCacheReadShare)] = "Cache read share",
        [nameof(KpiCacheWriteShare)] = "Cache write share",
        [nameof(KpiFootTokenShareBasis)] = "Shown by token mix, four components sum to all tokens · per-direction price split is planned",
        [nameof(KpiUnpriced)] = "Unpriced models",
        [nameof(KpiFootUnpriced)] = "Models without prices · cost must not default to zero · global scope (accumulated since startup), does not follow filters",
        [nameof(KpiFootUnpricedWhere)] = "Set a price in Data & pricing → Model catalog, or link the model name to an existing entry",
        [nameof(PanelCostBasis)] = "Cost calculation basis",
        [nameof(ThItem)] = "Item",
        [nameof(ThSuggestedDisplay)] = "Suggested display",
        [nameof(ThCaveats)] = "Caveats",
        [nameof(UnpricedCountFormat)] = "{0}",
        [nameof(NoUnpricedModels)] = "No unpriced models",
        [nameof(UnknownCostPartialNoteFormat)] = "Estimated total cost is the known-cost floor (${0}+): some models are unpriced and their cost is unknown — excluded from totals (see “Unpriced models”).",
        [nameof(UnknownCostAllNote)] = "All cost in this range is unknown: every model with usage here lacks prices, so no cost was added to any total (never folded into 0).",
        [nameof(CostBasisRealItem)] = "Billed cost",
        [nameof(CostBasisRealStance)] = "Preferred",
        [nameof(CostBasisRealNote)] = "Used directly when logs carry costUSD (same priority as ccusage; reconciliation evidence in docs/reconciliation); only used when the source provides reliable billing data.",
        [nameof(CostBasisEstimateItem)] = "Estimated cost",
        [nameof(CostBasisEstimateStance)] = "Model price table",
        [nameof(CostBasisEstimateNote)] = "Estimated from the price snapshot with three-level fallback: user overrides → models.dev remote data → built-in snapshot; cache input (5m/1h) priced separately. Amounts are computed at ingestion with the price source hit at the time — the page does not re-convert them.",
        [nameof(CostBasisUnknownItem)] = "Unknown cost",
        [nameof(CostBasisUnknownStance)] = "Excluded or labeled",
        [nameof(CostBasisUnknownNote)] = "Unpriced models keep an “unknown” cost and are never folded into totals as 0; see “Unpriced models” for the list and the models page for per-model details.",

        [nameof(NoUsageInRange)] = "No usage records in this range",
        [nameof(HeatmapNoDataTooltip)] = "{0} · no data",
        [nameof(DonutCenterSubtitle)] = "Total tokens",
        [nameof(ChartTipIn)] = "in",
        [nameof(ChartTipOut)] = "out",
        [nameof(ChartTipTotal)] = "tot",
        [nameof(ChartTipTokenUnit)] = "tok",
        [nameof(ChartTipNoDataZeroFilled)] = "no data (zero-filled)",
        [nameof(ChartTipCostUnknown)] = "cost unknown",
        [nameof(ChartTipNoCostData)] = "no cost data",
        [nameof(ChartTipSessionsFormat)] = "{0} sessions",
        [nameof(ChartTipHourNotYet)] = "not reached yet",
        [nameof(AttributionSessionStart)] = "grouped by session start time",
        [nameof(AttributionRecordTimestamp)] = "grouped by when usage occurred",
        [nameof(TrendUnattributedNoteFormat)] = "{0} tokens without minute-level timestamps are not included in the hourly distribution",

        [nameof(AnomalyCostSpikeFormat)] = "Today's cost is {1:0.0}× the {0}-day average",

        // ── 插件区块（Task 8）──
        [nameof(PluginSectionTitle)] = "Plugins",
        [nameof(PluginSectionDescription)] = "Install data-source plugins so private Agents show up in the existing views. Plugins are local third-party code — install only from trusted sources.",
        [nameof(PluginInstallButton)] = "Install plugin…",
        [nameof(PluginInstallWarningTitle)] = "Install plugin",
        [nameof(PluginInstallWarningBody)] = "This is local third-party code: it runs with the same permissions as Tokenmetry, can read your code, logs and session content, and may access the network; we cannot verify its origin. Install only plugins from trusted sources.",
        [nameof(PluginInstallConfirm)] = "Install",
        [nameof(PluginInstallCancel)] = "Cancel",
        [nameof(PluginAuthorUnverifiedFormat)] = "Author: {0} (unverified)",
        [nameof(PluginEnabled)] = "Enabled",
        [nameof(PluginDisabled)] = "Disabled",
        [nameof(PluginEnableAction)] = "Enable",
        [nameof(PluginDisableAction)] = "Disable",
        [nameof(PluginUninstallAction)] = "Uninstall",
        [nameof(PluginUninstallConfirm)] = "Uninstalling deletes the plugin files and cache; historical statistics are kept. Uninstall this plugin?",
        [nameof(PluginVersionFormat)] = "Version {0}",
        [nameof(PluginStatusUnscanned)] = "Not scanned yet",
        [nameof(PluginStatusScanning)] = "Scanning…",
        [nameof(PluginStatusOk)] = "Connected",
        [nameof(PluginStatusNoData)] = "No data found",
        [nameof(PluginStatusPartial)] = "Partial data",
        [nameof(PluginStatusError)] = "Scan failed",
        [nameof(PluginEmptyState)] = "No plugins installed. Plugins extend Tokenmetry with private Agents: after installing a .tkmplugin package, its data appears in the statistics like a built-in Agent.",
        [nameof(PluginHostMissing)] = "The plugin host is unavailable (this build does not include it), so plugins cannot be installed or run.",
        [nameof(PluginInstallFailedFormat)] = "Installation failed: {0}",
        [nameof(PluginDisplayNameChangedWarningFormat)] = "This plugin's Agent name changes from \"{0}\" to \"{1}\"; historical data stays under \"{0}\".",
        [nameof(PluginUnsupportedApiVersionFormat)] = "Unsupported plugin API version (this build supports version {0}).",
        [nameof(PluginInvalidPackageFormat)] = "Invalid plugin package (validation failed)",

        // ── 模型目录（I-035：价格 / 厂商 / 图标的唯一出处；Q-010 起与 Zh 全量对齐，
        //    键奇偶由 English_CoversEveryChineseSourceKey 固化）──
        [nameof(CatalogPanelTitle)] = "Model catalog",
        [nameof(CatalogPanelHint)] = "Every model gets one stable ID — price, vendor and icon all hang off it. Model names seen in local data link here (map the ones auto-linking misses manually below), so statistics and pricing follow the same catalog. Edits re-price immediately.",
        [nameof(CatalogOfficialPriceNote)] = "Estimates use official list prices only: the catalog carries each model vendor's own pricing (international storefront first); third-party channel prices are not used. If a non-official provider prices differently, add an entry here — optionally scoped to a provider prefix so it only applies to that channel.",
        [nameof(ModelSearchPlaceholder)] = "Search model ID / display name / vendor",
        [nameof(FilterChipBuiltin)] = "Built-in",
        [nameof(FilterChipRemote)] = "Remote",
        [nameof(FilterChipUser)] = "Custom",
        [nameof(FilterChipOverridden)] = "Overridden",
        [nameof(CatalogNoMatch)] = "No matching entries",
        [nameof(CatalogEmpty)] = "Catalog is empty (built-in price snapshot missing)",
        [nameof(ThModelId)] = "Model ID",
        [nameof(ThModelVendor)] = "Vendor",
        [nameof(ThModelPrice)] = "Unit price (input / output)",
        [nameof(ThModelOrigin)] = "Origin",
        [nameof(ThModelActions)] = "Actions",
        [nameof(ModelPriceMissing)] = "Unpriced",
        [nameof(ModelOriginBuiltin)] = "Built-in",
        [nameof(ModelOriginRemote)] = "Remote",
        [nameof(ModelOriginUser)] = "Custom",
        [nameof(ModelOverriddenBadge)] = "Overridden",
        [nameof(ModelFormCreate)] = "Add model",
        [nameof(ModelFormEditFormat)] = "Edit: {0}",
        [nameof(ModelFormIdLabel)] = "Model ID (auto-lowercased, hyphenated)",
        [nameof(ModelFormScopeLabel)] = "Provider prefix (optional)",
        [nameof(ModelFormScopeHint)] = "Leave empty to price every source of this model. Fill in e.g. openrouter/z-ai to apply only to usage rows whose raw name is \"that prefix/model\" with exactly that provider path.",
        [nameof(ModelFormVendorLabel)] = "Vendor",
        [nameof(ModelFormDisplayNameLabel)] = "Display name (optional)",
        [nameof(ModelFormInputLabel)] = "Input price (USD / million tokens)",
        [nameof(ModelFormOutputLabel)] = "Output price (USD / million tokens)",
        [nameof(ModelFormCacheWriteLabel)] = "Cache write price",
        [nameof(ModelFormCacheReadLabel)] = "Cache read price",
        [nameof(ModelFormCancel)] = "Cancel",
        [nameof(ModelFormPriceHint)] = "Prices can be left empty (register the identity only); if filled, both are required. Cache write / read derive from the input price × 1.25 / × 0.1.",
        [nameof(ModelFormSave)] = "Save",
        [nameof(ModelFormReset)] = "Clear",
        [nameof(ModelFormErrorIdInvalid)] = "Invalid model ID: use lowercase letters and digits, hyphens between segments (e.g. glm-4-6)",
        [nameof(ModelFormErrorPricePair)] = "Fill both prices or leave both empty",
        [nameof(ModelFormErrorPriceNumber)] = "Prices must be non-negative numbers",
        [nameof(ModelFormErrorCacheNeedsInputPair)] = "Cache prices require input / output prices (cache derives from the input price)",
        [nameof(ModelFormAvatarLabel)] = "Avatar",
        [nameof(ModelFormAvatarHint)] = "Click the avatar to change it: inferred from the model name, or pick a built-in logo / letter / color / image.",
        [nameof(AvatarPickerTitle)] = "Set avatar",
        [nameof(AvatarModeAuto)] = "Auto",
        [nameof(AvatarModeVendor)] = "Built-in",
        [nameof(AvatarModeLetter)] = "Letter",
        [nameof(AvatarModeColor)] = "Color",
        [nameof(AvatarModeImage)] = "Image",
        [nameof(AvatarModeAutoHint)] = "Identify the vendor logo from the model ID; unknown names fall back to the generic help mark.",
        [nameof(AvatarModeVendorHint)] = "Pick any built-in vendor logo, no matching check — a wrong pick is still your avatar.",
        [nameof(AvatarModeLetterHint)] = "Letter avatar: 1 character only (a letter or a hanzi) — the icon slot is too small for more.",
        [nameof(AvatarLetterWatermark)] = "A",
        [nameof(AvatarModeColorHint)] = "Solid-color avatar: pick a color from the palette.",
        [nameof(AvatarModeImageHint)] = "Uploaded images are center-cropped to a square and compressed to a rounded 64×64 PNG (stored in the local settings.json; never session content).",
        [nameof(AvatarUploadButton)] = "Choose image…",
        [nameof(AvatarImageClear)] = "Remove image",
        [nameof(AvatarUploadFailed)] = "Could not decode the image: try another common format (PNG / JPG etc.).",
        [nameof(AvatarPickerConfirm)] = "OK",
        [nameof(ModelEditButton)] = "Edit",
        [nameof(ModelRemoveButton)] = "Remove override",
        [nameof(ModelDeleteButton)] = "Delete",
        [nameof(ToastRepricing)] = "Saved — re-pricing with the new prices…",

        // ── Share poster ──
        [nameof(SharePosterTitle)] = "Share poster",
        [nameof(SharePosterEntryTooltip)] = "Turn the current filters into a shareable poster",
        [nameof(SharePosterStyle)] = "Style",
        [nameof(SharePosterStyleTray)] = "Info card",
        [nameof(SharePosterStyleOverview)] = "Overview",
        [nameof(SharePosterStyleHeatmap)] = "Activity heatmap",
        [nameof(SharePosterStyleRhythm)] = "Usage rhythm",
        [nameof(SharePosterStyleMilestone)] = "Milestones",
        [nameof(SharePosterMilestonePortraitOnly)] = "The milestones style is portrait only: the narrative layout is designed for portrait social formats.",
        [nameof(SharePosterMilestoneStreak)] = "Longest streak",
        [nameof(SharePosterMilestoneStreakFormat)] = "{0} days",
        [nameof(SharePosterMilestoneTopModel)] = "Top model",
        [nameof(SharePosterUsageReport)] = "Usage report",
        [nameof(SharePosterMilestoneExactFormat)] = "{0} tokens",
        [nameof(SharePosterMilestoneModelCountFormat)] = "{0} tokens · {1} of total",
        [nameof(SharePosterLayout)] = "Layout",
        [nameof(SharePosterLayoutPortrait)] = "Portrait",
        [nameof(SharePosterLayoutLandscape)] = "Landscape",
        [nameof(SharePosterTheme)] = "Theme",
        [nameof(SharePosterThemeApp)] = "Follow app",
        [nameof(SharePosterThemeDark)] = "Dark",
        [nameof(SharePosterThemeLight)] = "Light",
        [nameof(SharePosterMask)] = "Project names",
        [nameof(SharePosterMaskOff)] = "Show",
        [nameof(SharePosterMaskPartial)] = "Blur after 4 characters",
        [nameof(SharePosterMaskFull)] = "Blur entire name",
        [nameof(SharePosterMaskHint)] = "\"Show\" prints project names exactly as they are — check before you share. Blurring only softens the text; it never replaces characters with placeholders.",
        [nameof(SharePosterTrayPortraitOnly)] = "The info-card style is portrait only: landscape would need a different information flow.",
        [nameof(SharePosterHeatmapLandscapeOnly)] = "The activity-heatmap style is landscape only: week columns would shrink below readability in portrait.",
        [nameof(SharePosterRhythmLandscapeOnly)] = "The usage-rhythm style is landscape only: 24 hour columns would be too cramped in portrait.",
        [nameof(SharePosterRhythmPeakFormat)] = "Peak: {0} {1} · {2}",
        [nameof(SharePosterHeatLess)] = "Less",
        [nameof(SharePosterHeatMore)] = "More",
        [nameof(SharePosterHeatCaption)] = "Each cell is a day; darker means more tokens used that day. The palest empty cells are outside the range.",
        [nameof(SharePosterRhythmCaption)] = "Each cell is an hour of the week; darker means more tokens used in that hour.",
        [nameof(SharePosterHeatActiveDays)] = "Active days",
        [nameof(SharePosterCopy)] = "Copy to clipboard",
        [nameof(SharePosterCopied)] = "Copied to clipboard",
        [nameof(SharePosterCopyFailed)] = "This system cannot copy images — use \"Save to file\" instead",
        [nameof(SharePosterSave)] = "Save to file",
        [nameof(SharePosterSavedFormat)] = "Saved: {0}",
        [nameof(SharePosterSaveFailedFormat)] = "Save failed: {0}",
        [nameof(SharePosterOpenFailedFormat)] = "Could not open the share poster: {0}",
        [nameof(SharePosterDayCountFormat)] = "{0} days with data",
        [nameof(SharePosterCopyFailedFormat)] = "Copy failed: {0}",
        [nameof(SharePosterSettingsTitle)] = "Share poster",
        [nameof(SharePosterSettingsHint)] = "The poster inherits the current filters from the top bar; these set the defaults the dialog opens with, and choices made in the dialog are remembered as the next defaults.",
        [nameof(SharePosterDefaultLayout)] = "Default layout",
        [nameof(SharePosterDefaultTheme)] = "Default theme",
        [nameof(SharePosterDefaultMask)] = "Default project names",
        [nameof(SharePosterTrayAgents)] = "Top agents",
        [nameof(SharePosterTrayModels)] = "Model usage",
        [nameof(SharePosterTrayByTokens)] = "By tokens",
        [nameof(SharePosterUpdating)] = "Updating…",
        [nameof(SharePosterUpdateFailedFormat)] = "Data refresh failed: {0}",
        [nameof(SharePosterStyleOptions)] = "Poster options",
        [nameof(SharePosterMargin)] = "Page margin",

        // ── I-CALC model price calculator (standalone tool) ──
        [nameof(ToolsMenuTitle)] = "Tools",
        [nameof(TrayPriceCalculator)] = "Model Price Calculator",
        [nameof(PriceCalculatorTitle)] = "Model Price Calculator",
        [nameof(PriceCalculatorModelLabel)] = "Model",
        [nameof(PriceCalculatorModelWatermark)] = "Type to filter, e.g. glm-5.3-flash",
        [nameof(PriceCalculatorPerMillionNote)] = "USD / 1M tokens",
        [nameof(PriceCalculatorManualPrices)] = "Enter prices manually",
        [nameof(PriceCalculatorManualInput)] = "Input",
        [nameof(PriceCalculatorManualCacheRead)] = "Cache read",
        [nameof(PriceCalculatorManualOutput)] = "Output",
        [nameof(PriceCalculatorManualRequired)] = "Required",
        [nameof(PriceCalculatorManualOptional)] = "Optional, defaults to input × 0.1",
        [nameof(PriceCalculatorInputTokens)] = "Input tokens",
        [nameof(PriceCalculatorCacheHitRate)] = "Cache hit rate (%)",
        [nameof(PriceCalculatorOutputTokens)] = "Output tokens",
        [nameof(PriceCalculatorInputWatermark)] = "e.g. 2e9 / 2B",
        [nameof(PriceCalculatorRateWatermark)] = "e.g. 80",
        [nameof(PriceCalculatorOutputWatermark)] = "e.g. 5M",
        [nameof(PriceCalculatorBreakdownTitle)] = "Cost breakdown",
        [nameof(PriceCalculatorCacheRead)] = "Cache read",
        [nameof(PriceCalculatorFreshInput)] = "Input (uncached)",
        [nameof(PriceCalculatorOutput)] = "Output",
        [nameof(PriceCalculatorTotal)] = "Total",
        [nameof(PriceCalculatorBlended)] = "Blended per 1M tokens",
        [nameof(PriceCalculatorNoPriceHint)] = "No price data for this model — enter prices manually",
        [nameof(PriceCalculatorInvalidNumber)] = "Some value can't be parsed — calculation paused",
        [nameof(PriceCalculatorUnitPriceTitle)] = "Unit price",
        [nameof(PriceCalculatorUsageTitle)] = "Usage",
        [nameof(PriceCalculatorModeDetail)] = "Itemized",
        [nameof(PriceCalculatorModeRatio)] = "Total + ratio",
        [nameof(PriceCalculatorCacheWritePrice)] = "Cache write price",
        [nameof(PriceCalculatorCacheWriteTokens)] = "Cache write tokens",
        [nameof(PriceCalculatorCacheWrite)] = "Cache write",
        [nameof(PriceCalculatorManualCacheWriteOptional)] = "Optional, defaults to input × 1.25",
        [nameof(PriceCalculatorRatioTotal)] = "Total tokens",
        [nameof(PriceCalculatorRatioPreset)] = "Ratio preset",
        [nameof(PriceCalculatorSavePreset)] = "+ Save current ratio",
        [nameof(PriceCalculatorPresetNameWatermark)] = "Preset name, e.g. Daily coding",
        [nameof(PriceCalculatorSave)] = "Save",
        [nameof(PriceCalculatorCancel)] = "Cancel",
        [nameof(PriceCalculatorDeletePreset)] = "Delete preset",
        [nameof(PriceCalculatorPresetCustomTag)] = "Custom",
        [nameof(PriceCalculatorRatioSum)] = "Ratio total",
        [nameof(PriceCalculatorRatioNormalizeNote)] = "· normalized by share",
        [nameof(PriceCalculatorFillTo100)] = "Fill to 100%",
        [nameof(PriceCalculatorHitSplitFormat)] = "Hit {0} / miss {1}",
        [nameof(PriceCalculatorTotalTokensFormat)] = "{0} tokens total",
        [nameof(PriceCalculatorEmptyTitle)] = "No estimate yet",
        [nameof(PriceCalculatorEmptyHint)] = "Pick a model or enter prices to see the cost breakdown",
        [nameof(PriceCalculatorCopy)] = "Copy estimate",
        [nameof(PriceCalculatorCopied)] = "Copied",
        [nameof(PriceCalculatorPresetSaved)] = "Saved",
        [nameof(PriceCalculatorPresetOverwritten)] = "Overwrote the same-name preset",
        [nameof(PriceCalculatorInputIncludesHint)] = "Includes cache hit and miss",
        [nameof(PriceCalculatorFirstRequestHint)] = "Written on the first request",
        [nameof(PriceCalculatorOutputGeneratedHint)] = "Generated by the model",
        [nameof(PriceCalculatorFieldInvalid)] = "Can't parse this number",
        [nameof(PriceCalculatorPresetChat)] = "Chat (short)",
        [nameof(PriceCalculatorPresetCode)] = "Coding (long sessions)",
        [nameof(PriceCalculatorPresetDoc)] = "Document analysis",
    };

    // ── D-024 新语种字典：字典体在 partial 分文件（Translations.ZhHant.cs 等）——字段声明
    //    集中在本文件、置于 Instance 之前，保证静态初始化顺序安全（见上注）；字段初始化只调
    //    Build*() 方法，方法调用不受跨文件字段初始化顺序影响。
    private static readonly Dictionary<string, string> ZhHant = BuildZhHant();
    private static readonly Dictionary<string, string> Ja = BuildJa();
    private static readonly Dictionary<string, string> Ko = BuildKo();
    private static readonly Dictionary<string, string> PtBr = BuildPtBr();
    private static readonly Dictionary<string, string> Ru = BuildRu();
    private static readonly Dictionary<string, string> Es = BuildEs();
    private static readonly Dictionary<string, string> De = BuildDe();
    private static readonly Dictionary<string, string> Fr = BuildFr();

    private static readonly string[] AllPropertyNames = typeof(Translations)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
        .Select(p => p.Name)
        .ToArray();

    public static Translations Instance { get; } = new();

    private Dictionary<string, string> _strings;
    private AppLanguage _currentLanguage;

    private Translations()
    {
        _currentLanguage = Resolve(AppLanguage.System, CultureInfo.CurrentUICulture);
        _strings = StringsFor(_currentLanguage);
    }

    private readonly WeakPropertyChangedEvent _propertyChanged = new();

    /// <summary>
    /// 语言切换广播。用弱引用事件源：VM / 页面重建后即使忘记退订，也不会被本进程级单例钉死。
    /// 具名实例方法按弱引用处理；匿名 lambda 与静态方法按强引用处理（见 WeakEvent 注释）。
    /// </summary>
    public event PropertyChangedEventHandler? PropertyChanged
    {
        add => _propertyChanged.Add(value);
        remove => _propertyChanged.Remove(value);
    }

    /// <summary>当前生效语言（system 偏好已解析为具体语言）。SetLanguage 对全部属性 raise 时，
    /// 本属性即为订阅方使用的「每次切换一次」信号（同 stupid-dict 约定）。</summary>
    public AppLanguage CurrentLanguage => _currentLanguage;

    /// <summary>切换语言并重建合并字典（对全部属性一次性 raise PropertyChanged；UI 线程调用约定与其他 UI 服务一致）。
    /// 解析结果与当前一致时跳过——启动路径每次 ApplyPreference 都会走到这里，同语言不广播、
    /// 避免无谓的全量重译（构造器已按初始解析结果建好字典）。</summary>
    public void SetLanguage(AppLanguage language)
    {
        var resolved = Resolve(language, CultureInfo.CurrentUICulture);
        if (resolved == _currentLanguage)
        {
            return;
        }

        _strings = StringsFor(resolved);
        _currentLanguage = resolved;
        // 一次快照广播全部属性名：切换路径是「几百个属性 × 全部订阅者」，逐个 raise 会反复取快照。
        _propertyChanged.Raise(this, AllPropertyNames);
    }

    /// <summary>AppSettings.Language 字符串偏好（统一小写："zh"/"zh-hant"/"en"/"ja"/"ko"/"pt-br"/"ru"）→
    /// SetLanguage；未知/空值如实回落 system。</summary>
    public static void ApplyPreference(string? preference)
    {
        var language = (preference?.Trim().ToLowerInvariant()) switch
        {
            "zh" => AppLanguage.SimplifiedChinese,
            "zh-hant" => AppLanguage.TraditionalChinese,
            "en" => AppLanguage.English,
            "ja" => AppLanguage.Japanese,
            "ko" => AppLanguage.Korean,
            "pt-br" => AppLanguage.BrazilianPortuguese,
            "ru" => AppLanguage.Russian,
            "es" => AppLanguage.Spanish,
            "de" => AppLanguage.German,
            "fr" => AppLanguage.French,
            _ => AppLanguage.System,
        };
        Instance.SetLanguage(language);
    }

    internal static AppLanguage Resolve(AppLanguage preference, CultureInfo uiCulture) => preference switch
    {
        AppLanguage.SimplifiedChinese => AppLanguage.SimplifiedChinese,
        AppLanguage.TraditionalChinese => AppLanguage.TraditionalChinese,
        AppLanguage.English => AppLanguage.English,
        AppLanguage.Japanese => AppLanguage.Japanese,
        AppLanguage.Korean => AppLanguage.Korean,
        AppLanguage.BrazilianPortuguese => AppLanguage.BrazilianPortuguese,
        AppLanguage.Russian => AppLanguage.Russian,
        AppLanguage.Spanish => AppLanguage.Spanish,
        AppLanguage.German => AppLanguage.German,
        AppLanguage.French => AppLanguage.French,
        _ => ResolveSystem(uiCulture),
    };

    /// <summary>system 偏好 → 按 OS UI 语言映射：zh 系按书写系统分简繁（zh-TW/zh-HK/zh-MO/zh-Hant*
    /// → 繁体，其余 zh → 简体），ja/ko/pt/ru/es/de/fr 直达对应语言，pt 系统一落 pt-BR（唯一葡语变体），
    /// 未支持语种落 English（开发者通用回退）。</summary>
    private static AppLanguage ResolveSystem(CultureInfo uiCulture)
    {
        switch (uiCulture.TwoLetterISOLanguageName)
        {
            case "zh":
                var name = uiCulture.Name;
                return name.Contains("-Hant", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith("-TW", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith("-HK", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith("-MO", StringComparison.OrdinalIgnoreCase)
                    ? AppLanguage.TraditionalChinese
                    : AppLanguage.SimplifiedChinese;
            case "ja":
                return AppLanguage.Japanese;
            case "ko":
                return AppLanguage.Korean;
            case "pt":
                return AppLanguage.BrazilianPortuguese;
            case "ru":
                return AppLanguage.Russian;
            case "es":
                return AppLanguage.Spanish;
            case "de":
                return AppLanguage.German;
            case "fr":
                return AppLanguage.French;
            default:
                return AppLanguage.English;
        }
    }

    /// <summary>回退链：语种缺 key 时按链序回落（末级最兜底）。新语种 → 英文 → 简体；
    /// zh-Hant → 简体；en → 简体；zh 即源。链序即 <see cref="StringsFor"/> 的合并覆盖序。
    /// 链按设计不被触发（各语种全量覆盖由 TranslationsTests 固化），作为漏译安全网存在。</summary>
    internal static IReadOnlyList<Dictionary<string, string>> FallbackChain(AppLanguage language) => language switch
    {
        AppLanguage.TraditionalChinese => [ZhHant, Zh],
        AppLanguage.English => [En, Zh],
        AppLanguage.Japanese => [Ja, En, Zh],
        AppLanguage.Korean => [Ko, En, Zh],
        AppLanguage.BrazilianPortuguese => [PtBr, En, Zh],
        AppLanguage.Russian => [Ru, En, Zh],
        AppLanguage.Spanish => [Es, En, Zh],
        AppLanguage.German => [De, En, Zh],
        AppLanguage.French => [Fr, En, Zh],
        _ => [Zh],
    };

    /// <summary>按回退链从末级到首级逐层覆盖出合并字典（上层缺 key 时自然露下层语言）。</summary>
    private static Dictionary<string, string> StringsFor(AppLanguage language)
    {
        var chain = FallbackChain(language);
        var merged = new Dictionary<string, string>(chain[^1]);
        for (var i = chain.Count - 2; i >= 0; i--)
        {
            foreach (var (key, value) in chain[i])
            {
                merged[key] = value;
            }
        }

        return merged;
    }

    /// <summary>兜底：漏登记的 key 显示属性名本身（自暴露遗漏，同 stupid-dict 的 Get 约定）。</summary>
    private string Get([CallerMemberName] string? key = null) =>
        _strings.TryGetValue(key!, out var value) ? value : key!;

    // ── 导航与页面头 ──
    public string NavOverview => Get();
    public string NavSessions => Get();
    public string NavAgents => Get();
    public string NavModels => Get();
    public string NavProjects => Get();
    public string NavTime => Get();
    public string NavCost => Get();
    public string NavDataPricing => Get();
    public string NavSettings => Get();
    public string OverviewTitle => Get();
    public string OverviewSubtitle => Get();
    public string SessionsTitle => Get();
    public string SessionsSubtitle => Get();
    public string AgentsTitle => Get();
    public string AgentsSubtitle => Get();
    public string ModelsTitle => Get();
    public string ModelsSubtitle => Get();
    public string ProjectsTitle => Get();
    public string ProjectsSubtitle => Get();
    public string TimeTitle => Get();
    public string TimeSubtitle => Get();
    public string CostTitle => Get();
    public string CostSubtitle => Get();
    public string DataPricingTitle => Get();
    public string DataPricingSubtitle => Get();
    public string SettingsTitle => Get();
    public string SettingsSubtitle => Get();

    // ── 顶部栏 ──
    public string TopbarTimeRange => Get();
    public string TopbarAgent => Get();
    public string TopbarModel => Get();
    public string TopbarProject => Get();
    public string TopbarDevice => Get();
    /// <summary>顶栏宿主筛选标签。</summary>
    public string TopbarHost => Get();

    /// <summary>顶栏筛选入口（弹层标题 + 按钮文案）。</summary>
    public string TopbarFilters => Get();

    /// <summary>筛选弹层「重置全部」。</summary>
    public string TopbarFilterReset => Get();

    /// <summary>已启用筛选芯片的清除提示（{0}=维度名，{1}=当前值）。</summary>
    public string TopbarFilterClearTooltipFormat => Get();

    /// <summary>宿主筛选"不过滤"哨兵文案。</summary>
    public string AllHosts => Get();

    public string StatusStarting => Get();
    public string StatusScanning => Get();
    public string StatusNoLocalData => Get();
    public string StatusSourceError => Get();
    public string StatusReady => Get();
    public string NotRefreshedYet => Get();
    public string LastUpdatedFormat => Get();
    public string TooltipRefreshNow => Get();

    // ── 首次初始化遮罩 ──
    public string InitializingTitle => Get();
    public string InitializingSubtitle => Get();

    // ── 会话页 ──
    public string LabelModels => Get();
    public string LabelProjectDir => Get();
    public string DetailClose => Get();
    public string DetailFirstActivity => Get();
    public string DetailCacheWrite => Get();
    public string DetailCacheWrite5m => Get();
    public string DetailCacheWrite1h => Get();

    // ── 全局筛选选项 ──
    public string TimeRangeToday => Get();
    public string TimeRangeYesterday => Get();
    public string TimeRangeThisWeek => Get();
    public string TimeRangeLastWeek => Get();
    public string TimeRangeThisMonth => Get();
    public string TimeRangeLastMonth => Get();
    public string TimeRangeRollingDays => Get();
    public string TimeRangeAll => Get();
    public string TimeRangeCustom => Get();
    public string TimeRangeCustomDates => Get();
    public string TimeRangeCustomEntry => Get();
    public string TimeRangeCustomPanelTitle => Get();
    public string TimeRangeCustomBack => Get();
    public string TimeRangeCustomFrom => Get();
    public string TimeRangeCustomTo => Get();
    public string TimeRangeCustomDateFormatHint => Get();
    public string TimeRangeCustomInvalidDate => Get();
    public string TimeRangeCustomStartAfterEnd => Get();
    public string TimeRangeCustomSummaryFormat => Get();
    public string TimeRangeCustomDaysFormat => Get();
    public string TimeRangeCustomApply => Get();
    public string TimeRangeCustomCancel => Get();
    public string TimeRangeTimelineName => Get();
    public string TimeRangeTimelineHelp => Get();
    public string TimeRangeTimelineLoading => Get();
    public string TimeRangeTimelineEmpty => Get();
    public string TimeRangePresetsSection => Get();
    public string TimeRangeAddPreset => Get();
    public string TimeRangeQuickSpanFormat => Get();
    public string TimeRangeQuickSpanHelpFormat => Get();
    public string TimeRangeCalendarHelp => Get();
    public string TimeRangeCalendarPreviousMonths => Get();
    public string TimeRangeCalendarNextMonths => Get();
    public string TimePresetDaysLabel => Get();
    public string TimePresetDelete => Get();
    public string TimePresetErrorInvalid => Get();
    public string TimePresetErrorDays => Get();
    public string TimePresetErrorLimit => Get();
    public string TimePresetErrorDuplicate => Get();
    public string TimePresetManage => Get();
    public string TimePresetManagerTitle => Get();
    public string TimePresetNameLabel => Get();
    public string TimePresetNameWatermark => Get();
    public string TimePresetRangeLabel => Get();
    public string TimePresetRangeRollingN => Get();
    public string TimePresetPreviewLabel => Get();
    public string TimePresetSaveAction => Get();
    public string TimePresetDoneAction => Get();
    public string TimePresetDeleteConfirm => Get();
    public string TimePresetErrorBuiltIn => Get();
    public string TimePresetErrorNameTaken => Get();
    public string TimePresetEmpty => Get();
    public string AllAgents => Get();
    public string AllDevices => Get();
    public string SyncTitle => Get();
    public string SyncEnable => Get();
    public string SyncDisable => Get();
    public string SyncModeOfficial => Get();
    public string SyncModeSelfHosted => Get();
    public string SyncOfficialUnavailableHint => Get();
    public string SyncEndpoint => Get();
    public string SyncToken => Get();
    public string SyncConnection => Get();
    public string SyncShowToken => Get();
    public string SyncHideToken => Get();
    public string SyncLoginGitHub => Get();
    public string SyncDeviceName => Get();
    public string SyncDevices => Get();
    public string SyncRename => Get();
    public string SyncRemove => Get();
    public string SyncRemoveConfirmTitle => Get();
    public string SyncRemoveConfirmMessage => Get();
    public string SyncNow => Get();
    public string SyncLastSync => Get();
    public string SyncStatusIdle => Get();
    public string SyncStatusSyncing => Get();
    public string SyncStatusError => Get();
    public string SyncDisabledHint => Get();
    public string SyncCredentialsRequired => Get();
    public string SyncRelayVersion => Get();
    public string SyncRelayVersionUnknown => Get();
    public string SyncRelayVersionOutdatedWarning => Get();
    public string SyncRelayVersionUnknownWarning => Get();
    public string SyncRelayVersionNewerWarning => Get();
    public string SyncCopyRelayUpgradeCommand => Get();
    public string SyncRelayUpgradeDocs => Get();
    public string SyncRelaySnapshotRejected => Get();
    public string SettingsSyncSection => Get();
    public string SettingsSyncHint => Get();
    public string SettingsSyncConflictTitle => Get();
    public string SettingsSyncConflictBody => Get();
    public string SettingsSyncConflictUseRemote => Get();
    public string SettingsSyncConflictUseLocal => Get();
    public string SettingsSyncConflictKeepLocal => Get();
    public string LeaderboardSection => Get();
    public string LeaderboardOptIn => Get();
    public string LeaderboardOptInHint => Get();
    public string LeaderboardDisplayName => Get();
    public string LeaderboardSave => Get();
    public string LeaderboardViewOnWeb => Get();
    public string ThisDevice => Get();
    public string AllModels => Get();
    public string AllProjects => Get();

    // ── 托盘 ──
    public string TrayTooltip => Get();
    public string TrayTodaySummaryFormat => Get();
    public string TrayTodayNoData => Get();
    public string TrayOpenWindow => Get();
    public string TrayRefreshNow => Get();
    public string TraySettings => Get();
    public string TrayExit => Get();
    public string FirstCloseDialogTitle => Get();
    public string FirstCloseDialogBody => Get();
    public string FirstCloseExitButton => Get();
    public string FirstCloseTrayButton => Get();

    // ── 状态栏快捷信息窗（D-015）──
    public string PopoverLiveIdle => Get();
    public string PopoverLiveActive => Get();
    public string PopoverScanning => Get();
    public string PopoverTodayTokens => Get();
    public string PopoverTodayTokensCap => Get();
    public string PopoverCacheHit => Get();
    public string PopoverCacheCaption => Get();
    public string PopoverSegCache => Get();
    public string PopoverTopAgents => Get();
    public string PopoverTopModels => Get();
    public string PopoverRecentSessions => Get();
    public string PopoverOpenStats => Get();
    public string PopoverActiveBannerTitleFormat => Get();
    public string PopoverActiveBannerTitle => Get();
    public string PopoverActiveBannerSubtitleFormat => Get();
    public string PopoverRowRateFormat => Get();
    public string PopoverRowLastActiveFormat => Get();
    public string PopoverCostWarnBadgeFormat => Get();
    public string PopoverCostWarnBadge => Get();

    // ── 设置页 ──
    public string SourcesPanelTitle => Get();
    public string ThSource => Get();
    public string ThStatus => Get();
    public string ThLastScan => Get();
    public string ThRecords => Get();
    public string SourceMetaIdle => Get();
    public string SourceMetaScanning => Get();
    public string SourceMetaScanFailed => Get();
    public string StatusInProgressFormat => Get();
    public string ScanIdle => Get();
    public string ScanRunning => Get();
    public string StatusOk => Get();
    public string StatusPartial => Get();
    public string StatusNoData => Get();
    public string StatusError => Get();
    public string StatusNotScanned => Get();
    public string CaliberTitle => Get();
    public string BadgeAlways => Get();
    public string BadgeNotProvided => Get();
    public string CaliberDedupText => Get();
    public string CaliberDedupNote => Get();
    public string CaliberSplitText => Get();
    public string CaliberSplitNote => Get();
    public string CaliberUnknownPriceText => Get();
    public string CaliberUnknownPriceNote => Get();
    public string CaliberMergeText => Get();
    public string CaliberMergeNote => Get();
    public string CaliberLocalOnlyText => Get();
    public string CaliberLocalOnlyNote => Get();
    public string AliasPanelTitle => Get();
    public string AliasPanelHint => Get();
    public string AliasEmpty => Get();
    public string AliasSourceLabel => Get();
    public string AliasTargetLabel => Get();
    public string AliasSourcePlaceholder => Get();
    public string AliasTargetPlaceholder => Get();
    public string AliasAdd => Get();
    public string AliasRemove => Get();
    public string AliasErrorRequired => Get();
    public string AliasErrorSame => Get();
    public string AliasErrorTargetUnknown => Get();
    public string AliasCandidatesHint => Get();
    public string ModelRowAddModel => Get();
    public string ModelRowAddMapping => Get();
    public string AppearanceTitle => Get();
    public string LabelTheme => Get();
    public string ThemeLight => Get();
    public string ThemeDark => Get();
    public string ThemeSystem => Get();
    public string ThemeHint => Get();
    public string ThemePaletteDefault => Get();
    public string ThemeModeLabel => Get();
    public string ThemeModeHint => Get();
    public string ThemeOnlyLightBadge => Get();
    public string ThemeOnlyDarkBadge => Get();
    public string ThemeOnlyLightNote => Get();
    public string ThemeOnlyDarkNote => Get();
    public string LabelLanguage => Get();
    public string LanguageSystem => Get();
    public string LanguageZh => Get();
    public string LanguageZhHant => Get();
    public string LanguageEn => Get();
    public string LanguageJa => Get();
    public string LanguageKo => Get();
    public string LanguagePtBr => Get();
    public string LanguageRu => Get();
    public string LanguageEs => Get();
    public string LanguageDe => Get();
    public string LanguageFr => Get();
    public string LanguageHint => Get();
    public string LabelRefreshInterval => Get();
    public string RefreshIntervalMustBeNumber => Get();
    public string RefreshIntervalOutOfRange => Get();
    public string RefreshHint => Get();

    // ── 分享海报（入口 / 生成对话框 / 设置页）──
    public string SharePosterTitle => Get();
    public string SharePosterEntryTooltip => Get();
    public string SharePosterStyle => Get();
    public string SharePosterStyleTray => Get();
    public string SharePosterStyleOverview => Get();
    public string SharePosterStyleHeatmap => Get();
    public string SharePosterStyleRhythm => Get();
    public string SharePosterStyleMilestone => Get();
    public string SharePosterLayout => Get();
    public string SharePosterLayoutPortrait => Get();
    public string SharePosterLayoutLandscape => Get();
    public string SharePosterTheme => Get();
    public string SharePosterThemeApp => Get();
    public string SharePosterThemeDark => Get();
    public string SharePosterThemeLight => Get();
    public string SharePosterMask => Get();
    public string SharePosterMargin => Get();

    // ── I-CALC 模型计价器 ──
    public string ToolsMenuTitle => Get();
    public string TrayPriceCalculator => Get();
    public string PriceCalculatorTitle => Get();
    public string PriceCalculatorModelLabel => Get();
    public string PriceCalculatorModelWatermark => Get();
    public string PriceCalculatorPerMillionNote => Get();
    public string PriceCalculatorManualPrices => Get();
    public string PriceCalculatorManualInput => Get();
    public string PriceCalculatorManualCacheRead => Get();
    public string PriceCalculatorManualOutput => Get();
    public string PriceCalculatorManualRequired => Get();
    public string PriceCalculatorManualOptional => Get();
    public string PriceCalculatorInputTokens => Get();
    public string PriceCalculatorCacheHitRate => Get();
    public string PriceCalculatorOutputTokens => Get();
    public string PriceCalculatorInputWatermark => Get();
    public string PriceCalculatorRateWatermark => Get();
    public string PriceCalculatorOutputWatermark => Get();
    public string PriceCalculatorBreakdownTitle => Get();
    public string PriceCalculatorCacheRead => Get();
    public string PriceCalculatorFreshInput => Get();
    public string PriceCalculatorOutput => Get();
    public string PriceCalculatorTotal => Get();
    public string PriceCalculatorBlended => Get();
    public string PriceCalculatorNoPriceHint => Get();
    public string PriceCalculatorInvalidNumber => Get();
    public string PriceCalculatorUnitPriceTitle => Get();
    public string PriceCalculatorUsageTitle => Get();
    public string PriceCalculatorModeDetail => Get();
    public string PriceCalculatorModeRatio => Get();
    public string PriceCalculatorCacheWritePrice => Get();
    public string PriceCalculatorCacheWriteTokens => Get();
    public string PriceCalculatorCacheWrite => Get();
    public string PriceCalculatorManualCacheWriteOptional => Get();
    public string PriceCalculatorRatioTotal => Get();
    public string PriceCalculatorRatioPreset => Get();
    public string PriceCalculatorSavePreset => Get();
    public string PriceCalculatorPresetNameWatermark => Get();
    public string PriceCalculatorSave => Get();
    public string PriceCalculatorCancel => Get();
    public string PriceCalculatorDeletePreset => Get();
    public string PriceCalculatorPresetCustomTag => Get();
    public string PriceCalculatorRatioSum => Get();
    public string PriceCalculatorRatioNormalizeNote => Get();
    public string PriceCalculatorFillTo100 => Get();
    public string PriceCalculatorHitSplitFormat => Get();
    public string PriceCalculatorTotalTokensFormat => Get();
    public string PriceCalculatorEmptyTitle => Get();
    public string PriceCalculatorEmptyHint => Get();
    public string PriceCalculatorCopy => Get();
    public string PriceCalculatorCopied => Get();
    public string PriceCalculatorPresetSaved => Get();
    public string PriceCalculatorPresetOverwritten => Get();
    public string PriceCalculatorInputIncludesHint => Get();
    public string PriceCalculatorFirstRequestHint => Get();
    public string PriceCalculatorOutputGeneratedHint => Get();
    public string PriceCalculatorFieldInvalid => Get();
    public string PriceCalculatorPresetChat => Get();
    public string PriceCalculatorPresetCode => Get();
    public string PriceCalculatorPresetDoc => Get();
    public string SharePosterMaskOff => Get();
    public string SharePosterMaskPartial => Get();
    public string SharePosterMaskFull => Get();
    public string SharePosterMaskHint => Get();
    public string SharePosterTrayPortraitOnly => Get();
    public string SharePosterHeatmapLandscapeOnly => Get();
    public string SharePosterRhythmLandscapeOnly => Get();
    public string SharePosterRhythmPeakFormat => Get();
    public string SharePosterMilestonePortraitOnly => Get();
    public string SharePosterMilestoneStreak => Get();
    public string SharePosterMilestoneStreakFormat => Get();
    public string SharePosterMilestoneTopModel => Get();
    public string SharePosterUsageReport => Get();
    public string SharePosterMilestoneExactFormat => Get();
    public string SharePosterMilestoneModelCountFormat => Get();
    public string SharePosterHeatLess => Get();
    public string SharePosterHeatMore => Get();
    public string SharePosterHeatCaption => Get();
    public string SharePosterRhythmCaption => Get();
    public string SharePosterHeatActiveDays => Get();
    public string SharePosterCopy => Get();
    public string SharePosterCopied => Get();
    public string SharePosterCopyFailed => Get();
    public string SharePosterSave => Get();
    public string SharePosterSavedFormat => Get();
    public string SharePosterSaveFailedFormat => Get();
    public string SharePosterOpenFailedFormat => Get();
    public string SharePosterTrayAgents => Get();
    public string SharePosterTrayModels => Get();
    public string SharePosterTrayByTokens => Get();
    public string SharePosterUpdating => Get();
    public string SharePosterUpdateFailedFormat => Get();
    public string SharePosterStyleOptions => Get();
    public string SharePosterDayCountFormat => Get();
    public string SharePosterCopyFailedFormat => Get();
    public string SharePosterSettingsTitle => Get();
    public string SharePosterSettingsHint => Get();
    public string SharePosterDefaultLayout => Get();
    public string SharePosterDefaultTheme => Get();
    public string SharePosterDefaultMask => Get();
    public string CheckMinimizeToTrayOnClose => Get();
    public string CheckMinimizeToTrayOnCloseHint => Get();
    public string CheckAutoStartOnBoot => Get();
    public string CheckAutoStartOnBootHint => Get();
    public string CheckFileLogging => Get();
    public string CheckFileLoggingHint => Get();
    public string LabelLogFile => Get();
    public string SettingsOpenLogFolder => Get();
    public string LocalPathsTitle => Get();
    public string LabelCacheDb => Get();
    public string LabelSettingsFile => Get();
    public string SettingsOpenDataFolder => Get();
    public string AboutTitle => Get();
    public string LabelCurrentVersion => Get();
    public string LabelCopyright => Get();
    public string LabelLicense => Get();
    public string LabelRepository => Get();
    public string AboutWarrantyHint => Get();
    public string AboutStarHint => Get();
    public string SettingsCheckUpdate => Get();
    public string SettingsDownloadUpdate => Get();
    public string SettingsOpenReleasePage => Get();
    public string UpdateChecking => Get();
    public string UpdateUpToDate => Get();
    public string UpdateAvailableFormat => Get();
    public string UpdateCheckFailed => Get();
    public string UpdateDownloading => Get();
    public string UpdateDownloadingPercent => Get();
    public string UpdateDownloaded => Get();
    public string UpdateInstalling => Get();
    public string BannerAvailableTitle => Get();
    public string BannerAvailableDetail => Get();
    public string BannerReadyTitle => Get();
    public string BannerReadyDetail => Get();
    public string BannerDownloadingTitle => Get();
    public string BannerRestartingTitle => Get();
    public string BannerUpgradedTitle => Get();
    public string BannerUpgradedDetail => Get();
    public string BannerApplyFailedTitle => Get();
    public string BannerApplyFailedDetail => Get();
    public string BannerFailedDetail => Get();
    public string ActionUpdateNow => Get();
    public string ActionRestartNow => Get();
    public string ActionLater => Get();
    public string ActionDismiss => Get();
    public string ActionCancelDownload => Get();
    public string ActionRevealBackup => Get();
    public string AboutHintInstaller => Get();
    public string UpdateDownloadFailed => Get();
    public string AboutHint => Get();
    public string TrayUpdateCheck => Get();
    public string TrayUpdateChecking => Get();
    public string TrayUpdateAvailable => Get();
    public string ToastScanDone => Get();
    public string ToastScanFailed => Get();

    // ── 启动错误窗 ──
    public string StartupErrorTitle => Get();
    public string StartupErrorExit => Get();
    public string StartupErrorBodyFormat => Get();

    // ── 总览页 ──
    public string KpiTotalTokens => Get();
    public string KpiEstimatedCost => Get();
    public string KpiSessions => Get();
    public string KpiCacheShare => Get();
    public string KpiFootVsPrevious => Get();
    public string KpiFootPriceEstimate => Get();
    public string KpiFootAcrossAgents => Get();
    public string KpiFootCacheOfInput => Get();
    public string LegendDaily => Get();
    public string LegendInput => Get();
    public string LegendOutput => Get();
    public string LegendTotal => Get();
    public string LegendHourly => Get();
    public string PanelTrend => Get();
    public string MetaByTotalTokens => Get();
    public string PanelAgentDonut => Get();
    public string PanelDeviceShare => Get();
    public string ViewByDevice => Get();
    public string ViewByAgent => Get();
    public string DeviceStaleOneFormat => Get();
    public string DeviceStaleManyFormat => Get();
    public string ViewDetails => Get();
    public string PanelModelDistribution => Get();
    public string ThModel => Get();
    public string ThTokenCount => Get();
    public string ThShare => Get();
    public string NoData => Get();
    public string MetaNormalizedAcrossSources => Get();
    public string PanelTypeDonut => Get();
    public string PanelProjectRanking => Get();
    public string PanelCostTrend => Get();
    public string MetaEstimateUsd => Get();
    public string LoadErrorFormat => Get();
    public string Unknown => Get();
    public string OthersSegment => Get();
    public string TokenTypeInput => Get();
    public string TokenTypeOutput => Get();
    public string TokenTypeCache => Get();

    // ── 会话明细页 ──
    public string SearchPlaceholder => Get();
    public string SortByTokens => Get();
    public string SortByCost => Get();
    public string SortByRecent => Get();
    public string ThSession => Get();
    public string ThLastActivity => Get();
    public string NoMatchingSessions => Get();
    public string LoadMore => Get();
    public string CountTextFormat => Get();
    public string LoadMoreErrorFormat => Get();
    public string RelTimeNow => Get();
    public string RelTimeMinutesAgo => Get();
    public string RelTimeHoursAgo => Get();
    public string RelTimeDaysAgo => Get();

    // ── Agent 统计页 ──
    public string MetaClickableForSessions => Get();
    public string PanelAgentRanking => Get();
    public string ThSessionCount => Get();
    public string ThInputTokens => Get();
    public string ThOutputTokens => Get();
    public string ThTotalTokens => Get();
    public string AgentKpiFootFormat => Get();
    /// <summary>宿主为空串（未识别）时展示的文案：用户直接使用 CLI。</summary>
    public string HostLocalCli => Get();

    /// <summary>Agent 行的宿主拆分项（{0}=宿主名 / 本机 CLI，{1}=百分比整数）。</summary>
    public string HostSplitFormat => Get();


    // ── 模型统计页 ──
    public string MetaMissingPriceUnknown => Get();
    public string PanelModelDetails => Get();
    public string ThAssociatedAgents => Get();
    public string ThCacheRead => Get();
    public string ThCost => Get();
    public string TooltipUnknownCostChip => Get();
    public string AssociatedAgentsMultiFormat => Get();
    public string ProviderSingleFormat => Get();
    public string ProviderMultiFormat => Get();
    public string TotalsModelCountFormat => Get();
    public string TotalsUnknownNoteFormat => Get();

    // ── 插件区块（Task 8）──
    public string PluginSectionTitle => Get();
    public string PluginSectionDescription => Get();
    public string PluginInstallButton => Get();
    public string PluginInstallWarningTitle => Get();
    public string PluginInstallWarningBody => Get();
    public string PluginInstallConfirm => Get();
    public string PluginInstallCancel => Get();
    public string PluginAuthorUnverifiedFormat => Get();
    public string PluginEnabled => Get();
    public string PluginDisabled => Get();
    public string PluginEnableAction => Get();
    public string PluginDisableAction => Get();
    public string PluginUninstallAction => Get();
    public string PluginUninstallConfirm => Get();
    public string PluginVersionFormat => Get();
    public string PluginStatusUnscanned => Get();
    public string PluginStatusScanning => Get();
    public string PluginStatusOk => Get();
    public string PluginStatusNoData => Get();
    public string PluginStatusPartial => Get();
    public string PluginStatusError => Get();
    public string PluginEmptyState => Get();
    public string PluginHostMissing => Get();
    public string PluginInstallFailedFormat => Get();
    public string PluginDisplayNameChangedWarningFormat => Get();
    public string PluginUnsupportedApiVersionFormat => Get();
    public string PluginInvalidPackageFormat => Get();

    // ── 模型目录（I-035）──
    public string CatalogPanelTitle => Get();
    public string CatalogPanelHint => Get();
    public string CatalogOfficialPriceNote => Get();
    public string CatalogEmpty => Get();
    public string ModelSearchPlaceholder => Get();
    public string FilterChipBuiltin => Get();
    public string FilterChipRemote => Get();
    public string FilterChipUser => Get();
    public string FilterChipOverridden => Get();
    public string CatalogNoMatch => Get();
    public string ThModelId => Get();
    public string ThModelVendor => Get();
    public string ThModelPrice => Get();
    public string ThModelOrigin => Get();
    public string ThModelActions => Get();
    public string ModelPriceMissing => Get();
    public string ModelOriginBuiltin => Get();
    public string ModelOriginRemote => Get();
    public string ModelOriginUser => Get();
    public string ModelOverriddenBadge => Get();
    public string ModelFormCreate => Get();
    public string ModelFormEditFormat => Get();
    public string ModelFormIdLabel => Get();
    public string ModelFormScopeLabel => Get();
    public string ModelFormScopeHint => Get();
    public string ModelFormVendorLabel => Get();
    public string ModelFormDisplayNameLabel => Get();
    public string ModelFormInputLabel => Get();
    public string ModelFormOutputLabel => Get();
    public string ModelFormCacheWriteLabel => Get();
    public string ModelFormCacheReadLabel => Get();
    public string ModelFormCancel => Get();
    public string ModelFormAvatarLabel => Get();
    public string ModelFormAvatarHint => Get();
    public string AvatarPickerTitle => Get();
    public string AvatarModeAuto => Get();
    public string AvatarModeVendor => Get();
    public string AvatarModeLetter => Get();
    public string AvatarModeColor => Get();
    public string AvatarModeImage => Get();
    public string AvatarModeAutoHint => Get();
    public string AvatarModeVendorHint => Get();
    public string AvatarModeLetterHint => Get();
    public string AvatarLetterWatermark => Get();
    public string AvatarModeColorHint => Get();
    public string AvatarModeImageHint => Get();
    public string AvatarUploadButton => Get();
    public string AvatarImageClear => Get();
    public string AvatarUploadFailed => Get();
    public string AvatarPickerConfirm => Get();
    public string ModelFormPriceHint => Get();
    public string ModelFormSave => Get();
    public string ModelFormReset => Get();
    public string ModelFormErrorIdInvalid => Get();
    public string ModelFormErrorPricePair => Get();
    public string ModelFormErrorPriceNumber => Get();
    public string ModelFormErrorCacheNeedsInputPair => Get();
    public string ModelEditButton => Get();
    public string ModelRemoveButton => Get();
    public string ModelDeleteButton => Get();
    public string ToastRepricing => Get();

    // ── 项目统计页 ──
    public string PanelProjectRankingShort => Get();
    public string ThAvgPerSession => Get();
    public string ProjectRowOpenFolder => Get();
    public string ProjectRowOpenTerminal => Get();
    public string ProjectRowOpenUnavailable => Get();
    public string ProjectRowOpenInAppFormat => Get();
    public string ProjectRowOpenTerminalNamedFormat => Get();
    public string ToastExternalAppOpenFailedFormat => Get();
    public string ToastProjectPathMissing => Get();
    public string ToastProjectOpenFailed => Get();
    public string ToastTerminalUnavailable => Get();

    // ── 时间分析页 ──
    public string MetaLocalTimePrecise => Get();
    public string PanelHourlyDistribution => Get();
    public string MetaDailyTokenIntensity => Get();
    public string PanelActivityCalendar => Get();
    public string HeatmapLegend => Get();
    public string PanelObservations => Get();
    public string UnknownNoteFormat => Get();
    public string UnknownNoteTokensSuffix => Get();
    public string TimeObsPeakTitle => Get();
    public string TimeObsPeakDesc => Get();
    public string TimeObsSessionTitle => Get();
    public string TimeObsSessionDesc => Get();
    public string TimeObsBoundaryTitle => Get();
    public string TimeObsBoundaryDesc => Get();

    // ── D-021 时间 KPI 行 + 星期分布 ──
    public string KpiPeakHour => Get();
    public string KpiPeakDay => Get();
    public string KpiDailyAverage => Get();
    public string KpiActiveDays => Get();
    public string KpiPeakHourFootFormat => Get();
    public string KpiPeakDayFootFormat => Get();
    public string KpiDailyAverageFootFormat => Get();
    public string KpiActiveDaysFootWindowFormat => Get();
    public string KpiActiveDaysFootSinceFormat => Get();
    public string PanelWeekdayDistribution => Get();
    public string WeekdayMetaFormat => Get();
    public string WeekdayBasisFoot => Get();
    public string WeekdayMon => Get();
    public string WeekdayTue => Get();
    public string WeekdayWed => Get();
    public string WeekdayThu => Get();
    public string WeekdayFri => Get();
    public string WeekdaySat => Get();
    public string WeekdaySun => Get();

    // ── 成本分析页 ──
    public string KpiTotalCost => Get();
    public string KpiFootKnownCostOnly => Get();
    public string KpiInputCostShare => Get();
    public string KpiOutputCostShare => Get();
    public string KpiCacheReadShare => Get();
    public string KpiCacheWriteShare => Get();
    public string KpiFootTokenShareBasis => Get();
    public string KpiUnpriced => Get();
    public string KpiFootUnpriced => Get();
    public string KpiFootUnpricedWhere => Get();
    public string PanelCostBasis => Get();
    public string ThItem => Get();
    public string ThSuggestedDisplay => Get();
    public string ThCaveats => Get();
    public string UnpricedCountFormat => Get();
    public string NoUnpricedModels => Get();
    public string UnknownCostPartialNoteFormat => Get();
    public string UnknownCostAllNote => Get();
    public string CostBasisRealItem => Get();
    public string CostBasisRealStance => Get();
    public string CostBasisRealNote => Get();
    public string CostBasisEstimateItem => Get();
    public string CostBasisEstimateStance => Get();
    public string CostBasisEstimateNote => Get();
    public string CostBasisUnknownItem => Get();
    public string CostBasisUnknownStance => Get();
    public string CostBasisUnknownNote => Get();

    // ── 图表控件 ──
    public string NoUsageInRange => Get();
    public string HeatmapNoDataTooltip => Get();
    public string DonutCenterSubtitle => Get();
    public string ChartTipIn => Get();
    public string ChartTipOut => Get();
    public string ChartTipTotal => Get();
    public string ChartTipTokenUnit => Get();
    public string ChartTipNoDataZeroFilled => Get();
    public string ChartTipCostUnknown => Get();
    public string ChartTipNoCostData => Get();
    public string ChartTipSessionsFormat => Get();
    public string ChartTipHourNotYet => Get();
    public string AttributionSessionStart => Get();
    public string AttributionRecordTimestamp => Get();
    public string TrendUnattributedNoteFormat => Get();

    // ── 异常检测 ──
    public string AnomalyCostSpikeFormat => Get();
}
