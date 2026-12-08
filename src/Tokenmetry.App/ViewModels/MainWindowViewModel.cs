using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tokenmetry.App.Localization;
using Tokenmetry.App.Services;
using Tokenmetry.App.Update;
using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Services;
using Tokenmetry.Core.Sync;

namespace Tokenmetry.App.ViewModels;

/// <summary>
/// D-003 应用外壳 VM：持有 9 项导航、当前页面（经路由 DataTemplates 映射到视图）、
/// 顶部栏全局筛选（FilterStateService）与数据状态展示。
/// </summary>
public partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    private bool _disposed;
    private readonly FilterStateService _filters;
    private readonly IUsageQueryService _usageQuery;
    private readonly ModelAvatarResolver? _avatars;

    /// <summary>同步状态（可选；测试隔离构造为 null）：总览设备镜头取设备清单/名字/last seen。</summary>
    private readonly SyncStateService? _syncState;

    /// <summary>Agent 图标解析（插件自定义图标，Task 7）：页面 VM 与分享海报共用；默认纯内置映射。</summary>
    private readonly AgentIconService _agentIcons;
    private readonly AgentCatalogService _agentCatalog;
    private readonly IToastService _toastService;
    private readonly PricingEngine _pricingEngine;
    private readonly BackgroundRefreshService? _refreshService;

    /// <summary>
    /// 项目行打开动作（canOpen 门禁 / 外部应用目录 / 图标 / toast）：总览项目排行与项目统计页共用
    /// 同一实例，菜单构建器也只此一套（外部应用默认进程级懒探测，不随页面重建重复扫描）。
    /// </summary>
    private readonly ProjectRowActions _projectActions;

    /// <summary>窗口标题只留品牌名（D-026）：副标题在 caption / 任务栏里重复侧栏品牌，且无人阅读。</summary>
    [ObservableProperty]
    private string _title = "Tokenmetry";

    [ObservableProperty]
    private NavigationItemViewModel? _selectedNavigation;

    /// <summary>当前页面 VM；视图由 MainWindow 的 DataTemplates 按实际类型路由。</summary>
    [ObservableProperty]
    private ViewModelBase? _currentPage;

    /// <summary>顶部栏数据源状态码（A-12 语义沿用 DashboardViewModel.Status：ok / refreshing /
    /// no data / error / loading）。文案经 <see cref="DataStatusText"/> 实时取串，语言切换重译。</summary>
    private string _dataStatusCode = "loading";

    /// <summary>顶部栏数据源状态文案（按状态码实时取串，初始为启动态——A-12：不再硬编码"就绪"）；
    /// 状态码由 BackgroundRefreshWiring 每轮回写（NoteDataSourceStatus）。</summary>
    public string DataStatusText => DescribeDataStatus(_dataStatusCode);

    private static string DescribeDataStatus(string status) => status switch
    {
        "error" => Translations.Instance.StatusSourceError,
        "no data" => Translations.Instance.StatusNoLocalData,
        "refreshing" => Translations.Instance.StatusScanning,
        "loading" => Translations.Instance.StatusStarting,
        _ => Translations.Instance.StatusReady,
    };

    /// <summary>顶部栏状态灯级别（A-12）：ok=绿 / warn=橙（无数据）/ error=红（本轮失败）。
    /// 经 Classes 条件绑定切换 Ellipse.status-dot 的 status-error/status-warn 类。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDataSourceError), nameof(IsDataSourceWarned))]
    private string _dataStatusLevel = "ok";

    /// <summary>A-12 状态灯红色态绑定（刷新失败）。</summary>
    public bool IsDataSourceError => DataStatusLevel == "error";

    /// <summary>首次使用初始化遮罩可见性：启动探测到 facts 库完全无数据（首次使用）时挂起，
    /// 启动首轮采集刷新结束（成败均然）摘除——只覆盖"初始化数据"这一阶段，不让遮罩挡住
    /// 诚实终态（no data 橙 / error 红 由顶栏状态灯呈现）。仅由启动路径
    /// <see cref="BeginStartupDataRefreshAsync"/> 维护，手动刷新 / 定时器轮次不挂遮罩。</summary>
    [ObservableProperty]
    private bool _isInitializingData;

    /// <summary>A-12 状态灯橙色态绑定（本轮扫描完成但无数据）。</summary>
    public bool IsDataSourceWarned => DataStatusLevel == "warn";

    /// <summary>顶部栏"最近更新"（按刷新时刻实时取串；初始未刷新态）。由 App.axaml.cs 的
    /// 后台刷新回调经 NoteDataRefreshed 更新；语言切换按存储的时刻重译。</summary>
    private DateTimeOffset? _lastRefreshedAt;

    public string LastUpdatedText => _lastRefreshedAt is { } at
        ? string.Format(Translations.Instance.LastUpdatedFormat, at.LocalDateTime)
        : Translations.Instance.NotRefreshedYet;

    /// <summary>
    /// 顶栏状态的紧凑主文案：就绪态只显示最近刷新时刻（如「17:30」，未刷新显示「尚未刷新」），
    /// 异常/过渡态显示完整状态词（未检出数据 / 数据源错误 / 扫描中）——状态异常不能藏进 ToolTip。
    /// 完整语义（状态 + 最近更新时间）挂在 <see cref="DataStatusTooltip"/> 上。
    /// </summary>
    public string DataStatusSummaryText => _dataStatusCode == "ok"
        ? (_lastRefreshedAt is { } at ? at.LocalDateTime.ToString("t") : Translations.Instance.NotRefreshedYet)
        : DataStatusText;

    /// <summary>状态灯悬停/无障碍文案：「本地数据源就绪 · 最近更新 17:30」。</summary>
    public string DataStatusTooltip => $"{DataStatusText} · {LastUpdatedText}";

    /// <summary>
    /// 页头「分享海报」请求（总览页 VM 经构造回调转发到此）。真正的窗口与 <c>ShowDialog</c> 在外壳层
    /// （<c>MainWindow</c>）——页面 VM 拿不到 TopLevel，本 VM 也不该直接开窗。
    /// </summary>
    public event Action? SharePosterRequested;

    /// <summary>侧栏 9 项导航（顺序同 ShellPages 注册表）。</summary>
    public IReadOnlyList<NavigationItemViewModel> NavigationItems { get; } = NavigationItemViewModel.CreateDefaults();

    /// <summary>全局筛选状态（顶部栏时间选择器 / Agent / Model / Project 下拉与各页 VM 共享）。</summary>
    public FilterStateService Filters => _filters;

    private readonly ObservableCollection<ActiveFilterChip> _activeFilterChips = [];

    /// <summary>
    /// 顶栏「已启用筛选」芯片（只含非默认维度，顺序 Agent → 模型 → 项目 → 设备 → 宿主）。
    /// 由 <see cref="OnFiltersPropertyChanged"/> 整组重建：筛选状态始终可见，不用打开筛选弹层确认
    /// 自己是不是在「被过滤的视图」里；芯片本身即清除入口。
    /// </summary>
    public ObservableCollection<ActiveFilterChip> ActiveFilterChips => _activeFilterChips;

    /// <summary>是否存在任一非默认维度筛选（筛选按钮角标 / 弹层「重置全部」可见性）。</summary>
    public bool HasActiveFilters => _activeFilterChips.Count > 0;

    /// <summary>已启用筛选的维度数（顶栏筛选按钮角标）。</summary>
    public int ActiveFilterCount => _activeFilterChips.Count;

    /// <summary>顶栏时间范围选择器（D-020：档位选择 + 我的预设管理 + 自定义日期的绑定面）。
    /// 预设服务未注入（测试隔离构造）时选择弹层照常、管理区诚实隐藏。</summary>
    public TimeRangePickerViewModel TimePicker { get; }

    /// <summary>S-004 拆分后两个单例页：设置页（应用偏好）与数据与计价页（数据源/口径/目录/别名），
    /// MainWindowViewModel 持有同一实例，外壳 CreatePage 复用。</summary>
    public SettingsViewModel Settings { get; }

    /// <summary>数据与计价页 VM（数据源表 / 口径 / 模型目录 / 别名映射），DI 单例同上。</summary>
    public DataPricingViewModel DataPricing { get; }

    /// <summary>顶部更新横幅（发现新版本 / 下载进度 / 重启生效 / 更新收尾提示）。
    /// 与设置页「关于」区、托盘菜单共享同一个 <see cref="UpdateService"/> 单例。</summary>
    public UpdateBannerViewModel UpdateBanner { get; }

    public MainWindowViewModel(
        FilterStateService filters,
        SettingsViewModel settings,
        DataPricingViewModel dataPricing,
        IUsageQueryService usageQuery,
        AgentCatalogService agentCatalog,
        IToastService toastService,
        PricingEngine pricingEngine,
        ModelAvatarResolver? avatars = null,
        BackgroundRefreshService? refreshService = null,
        TimeRangePresetService? timePresets = null,
        UpdateService? updateService = null,
        AgentIconService? agentIcons = null,
        SyncStateService? syncState = null)
    {
        _filters = filters;
        Settings = settings;
        DataPricing = dataPricing;
        _usageQuery = usageQuery;
        _avatars = avatars;
        _syncState = syncState;
        _agentIcons = agentIcons ?? AgentIconService.BuiltInOnly;
        _agentCatalog = agentCatalog;
        _toastService = toastService;
        _pricingEngine = pricingEngine;
        _projectActions = new ProjectRowActions(toastService);
        // 可选依赖（既有测试按 7 参构造）：App DI 注入容器内同一 BackgroundRefreshService 单例，
        // 顶栏手动刷新与定时器/托盘/设置页重扫共用同一单飞槽；未注入（测试）时刷新命令如实 no-op。
        _refreshService = refreshService;
        // D-020：时间范围选择器 VM 面共享同一 FilterStateService；预设服务可选（同上诚实降级）。
        // P2：注入查询服务后自定义面板内展示数据密度时间轴（拖动只改草稿，应用才查一次）。
        TimePicker = new TimeRangePickerViewModel(filters, timePresets, usageQuery);
        // 顶栏筛选芯片是筛选状态的无状态投影：任何维度（含 IsSyncEnabled 的设备维显隐）变化都整组重建。
        // 外壳 VM 与应用同生命周期，直订阅、无需退订。
        _filters.PropertyChanged += OnFiltersPropertyChanged;
        RebuildActiveFilterChips();
        // 更新横幅与设置页共用同一 UpdateService（设置页持有 DI 单例；测试可直接注入）。
        UpdateBanner = new UpdateBannerViewModel(updateService ?? settings.UpdateService);

        SelectedNavigation = NavigationItems[0];
        CurrentPage = CreatePage(PageId.Overview);
        // 外壳 VM 与应用同生命周期，直订阅语言切换信号（重译顶栏命令式文案），无需退订。
        Translations.Instance.PropertyChanged += OnTranslationsPropertyChanged;
        // D-008：外壳启动时异步拉取真实筛选选项（AgentCatalogService 缓存，单一真相源），
        // 拉到后写入 FilterStateService（顶部栏 Agent/Model/Project 三个全局下拉刷新）。
        // 失败诚实保持各维度 [全部] 单选项，不伪造占位清单（见 AgentCatalogService / FilterStateService 注释）。
        _ = LoadFilterOptionsAsync();
    }

    /// <summary>
    /// 语言切换重译：DataStatusText / LastUpdatedText 由状态码与时刻实时取串，此处 raise 即可；
    /// 侧栏导航标签由 NavigationItemViewModel 各自订阅重译。瞬态 toast 不回溯重译。
    /// </summary>
    private void OnTranslationsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Translations.CurrentLanguage))
        {
            OnPropertyChanged(nameof(DataStatusText));
            OnPropertyChanged(nameof(LastUpdatedText));
            OnPropertyChanged(nameof(DataStatusSummaryText));
            OnPropertyChanged(nameof(DataStatusTooltip));
            // 芯片的维度名来自词表；FilterStateService 也会广播空串，这里显式重建保证顺序无关。
            RebuildActiveFilterChips();
        }
    }

    /// <summary>
    /// 顶栏筛选变化 → 重建芯片。只关心五个选中维度 + 同步开关（设备维显隐）；
    /// 空串是「全属性变更」（语言切换 / 重置全部），同样整组重建。
    /// </summary>
    private void OnFiltersPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)
            || e.PropertyName == nameof(FilterStateService.Agent)
            || e.PropertyName == nameof(FilterStateService.Model)
            || e.PropertyName == nameof(FilterStateService.Project)
            || e.PropertyName == nameof(FilterStateService.Device)
            || e.PropertyName == nameof(FilterStateService.Host)
            || e.PropertyName == nameof(FilterStateService.IsSyncEnabled))
        {
            RebuildActiveFilterChips();
        }
    }

    /// <summary>按当前筛选状态整组重建芯片（不可变展示对象，不做增量 diff）。</summary>
    private void RebuildActiveFilterChips()
    {
        _activeFilterChips.Clear();

        AddFilterChip(FilterDimension.Agent, _filters.Agent.Id != AgentOption.AllId, _filters.Agent.Label);
        AddFilterChip(FilterDimension.Model, _filters.Model.Model is not null, _filters.Model.Label);
        AddFilterChip(FilterDimension.Project, _filters.Project.Path is not null, _filters.Project.Label);
        // 设备维只在同步开启时参与查询；关闭时即使残留选中值也不展示、不干扰单机用户。
        if (_filters.IsSyncEnabled)
        {
            AddFilterChip(
                FilterDimension.Device,
                _filters.Device.Id != DeviceFilterOption.AllId,
                _filters.Device.Label);
        }

        AddFilterChip(FilterDimension.Host, _filters.Host.Id != HostFilterOption.AllId, _filters.Host.Label);

        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(ActiveFilterCount));
    }

    private void AddFilterChip(FilterDimension dimension, bool isActive, string valueLabel)
    {
        if (!isActive)
        {
            return;
        }

        var dimensionLabel = dimension switch
        {
            FilterDimension.Agent => Translations.Instance.TopbarAgent,
            FilterDimension.Model => Translations.Instance.TopbarModel,
            FilterDimension.Project => Translations.Instance.TopbarProject,
            FilterDimension.Device => Translations.Instance.TopbarDevice,
            _ => Translations.Instance.TopbarHost,
        };

        _activeFilterChips.Add(new ActiveFilterChip(
            dimension,
            dimensionLabel,
            valueLabel,
            string.Format(Translations.Instance.TopbarFilterClearTooltipFormat, dimensionLabel, valueLabel),
            new RelayCommand(() => ClearFilterDimension(dimension))));
    }

    private void ClearFilterDimension(FilterDimension dimension)
    {
        switch (dimension)
        {
            case FilterDimension.Agent:
                _filters.Agent = AgentOption.All;
                break;
            case FilterDimension.Model:
                _filters.Model = ModelFilterOption.All;
                break;
            case FilterDimension.Project:
                _filters.Project = ProjectFilterOption.All;
                break;
            case FilterDimension.Device:
                _filters.Device = DeviceFilterOption.All;
                break;
            case FilterDimension.Host:
                _filters.Host = HostFilterOption.All;
                break;
        }
    }

    /// <summary>弹层「重置全部」：五个维度原子回落，时间范围保持当前档位（单轮重查，见服务注释）。</summary>
    [RelayCommand]
    private void ResetFilters() => _filters.ResetDimensionFilters();

    private async Task LoadFilterOptionsAsync()
    {
        // 三份选项各自独立加载：一份失败不影响其余两份（诚实保持哨兵，下次启动重试）
        try
        {
            var agents = await _agentCatalog.GetAgentOptionsAsync();
            _filters.UpdateAgentOptions(agents);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Tokenmetry] 全局 Agent 选项加载失败（保持\"所有 Agent\"单选项）：{ex.Message}");
        }

        try
        {
            var models = await _agentCatalog.GetModelOptionsAsync();
            _filters.UpdateModelOptions(models);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Tokenmetry] 全局模型选项加载失败（保持\"全部模型\"单选项）：{ex.Message}");
        }

        try
        {
            var projects = await _agentCatalog.GetProjectOptionsAsync();
            _filters.UpdateProjectOptions(projects);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Tokenmetry] 全局项目选项加载失败（保持\"全部项目\"单选项）：{ex.Message}");
        }

        try
        {
            var hosts = await _agentCatalog.GetHostOptionsAsync();
            _filters.UpdateHostOptions(hosts);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Tokenmetry] 全局宿主选项加载失败（保持\"所有宿主\"单选项）：{ex.Message}");
        }
    }

    partial void OnSelectedNavigationChanged(NavigationItemViewModel? value)
    {
        if (value is null)
        {
            return;
        }

        // 页面 VM 每次导航新建，旧实例先退订全局筛选（实现 IDisposable 的页面 VM 约定，
        // 见 PagePlaceholderViewModel/OverviewViewModel）；Settings/DataPricing 是 DI 单例，
        // 不属于本方法生命周期管理。
        (CurrentPage as IDisposable)?.Dispose();
        CurrentPage = CreatePage(value.Page.Id);
        // S-002：单例页重进刷新钩子——新页面就位后通知导航进入，数据与计价页的数据源表按最新扫描快照重建。
        (CurrentPage as INavigationAware)?.OnNavigatedTo();
    }

    /// <summary>设备清单读取委托（同步服务缺席时 null；总览设备镜头用）。</summary>
    private Func<CancellationToken, Task<IReadOnlyList<SyncDeviceInfo>>>? DeviceInfoLoader =>
        _syncState is null ? null : _syncState.ListDevicesAsync;

    private ViewModelBase CreatePage(PageId id) => id switch
    {
        PageId.Settings => Settings,
        PageId.DataPricing => DataPricing,
        // D-006/D-007：总览为真实页（KPI + 趋势 + 使用占比环 + 模型/项目/构成/成本趋势），
        // 随全局筛选刷新；GoToPage 经构造回调注入（「查看详情 ↗」跳模型/项目页），
        // 页面 VM 不反向引用本类型（Action<PageId> 单向注入，见 D-007 Dev Log 选型）。
        // 设备镜头（跨端同步）：设备清单/last seen 经 SyncStateService 单向注入，测试可缺席。
        PageId.Overview => new OverviewViewModel(
            ShellPages.For(id), _filters, _usageQuery, _avatars, GoToPage, RequestSharePoster, _projectActions,
            DeviceInfoLoader),
        // D-009/D-010/D-011：Agent / 模型 / 项目统计为真实页（随全局筛选刷新）。D-009 行点击经
        // OpenSessionsForAgent 跳会话页（全局单选 Agent 途径，见 AgentsViewModel 定案）；D-011 行点击
        // 经 OpenSessionsForProject 跳会话页（全局 Project 筛选途径——右栏撤除定案，见 ProjectsViewModel 定案）；
        // D-010 无行点击下钻，行右键（未知成本行）经 OpenAddModelFor / OpenAddMappingFor 跳数据与计价页
        // 补身份 / 补价。页面 VM 不反向引用本类型（回调单向注入，同 D-007 选型）。
        PageId.Agents => new AgentsViewModel(
            ShellPages.For(id), _filters, _usageQuery, OpenSessionsForAgent, _agentIcons),
        PageId.Models => new ModelsViewModel(ShellPages.For(id), _filters, _usageQuery, _avatars,
            OpenAddModelFor, OpenAddMappingFor, _agentIcons),
        PageId.Projects => new ProjectsViewModel(
            ShellPages.For(id), _filters, _usageQuery, OpenSessionsForProject, _projectActions),
        // D-008：会话明细为真实页（搜索防抖 + 排序 + 明细表 + 加载更多）；筛选全部来自
        // 顶栏全局四维（FilterStateService），页内只留搜索/排序（右栏撤除定案见类型说明）。
        PageId.Sessions => new SessionsViewModel(ShellPages.For(id), _filters, _usageQuery, _agentIcons),
        // D-012：时间分析为真实页（小时分布 + 活跃日历热力图 + 观察项表），随全局筛选刷新。
        PageId.Time => new TimeViewModel(ShellPages.For(id), _filters, _usageQuery),
        // D-013：成本分析为真实页（KPI 四卡 + 口径说明表）；待确认价格卡与定价引擎同一单例
        // （GetUnpricedModels 全局口径，不随筛选变化——CostViewModel 类型说明）。
        PageId.Cost => new CostViewModel(ShellPages.For(id), _filters, _usageQuery, _pricingEngine),
        _ => new PagePlaceholderViewModel(ShellPages.For(id), _filters),
    };

    /// <summary>
    /// D-009 Agent 排行行点击 → 会话页带该 Agent 筛选（决策点 2 定案：全局途径——顶部栏单选 Agent
    /// 是 Agent 维度的跨页筛选宿主，落地后可见、可经「所有 Agent」清除）。目标 Agent 不在选项清单
    /// （目录加载失败窗口期）时如实补入选项，不静默丢弃跳转。
    /// D-016 起状态栏弹层的 Agent 行点击同走本路由（public——既有路由的公开，非新增）。
    /// <b>竞态安全依赖的不变量（审查修复轮 P2 锁定）</b>：AgentCatalogService 的目录查询恒为
    /// <b>无界严格超集</b>（<see cref="UsageQueryFilter"/> 无界、facts 存在即在清单中）——因此
    /// "快照缺 X" 只可能因 X 晚于快照入库；此处的判重补入（AgentOption record 值相等 + AgentId 键判重）
    /// 才能保持幂等。目录查询语义一旦收窄（如随当前筛选收窄）本兜底即失效，改动前先读
    /// AgentCatalogService 的无界超集契约。
    /// </summary>
    public void OpenSessionsForAgent(string agentId)
    {
        var option = _filters.AgentOptions.FirstOrDefault(o => o.Id == agentId);
        if (option is null)
        {
            option = new AgentOption(agentId, agentId);
            _filters.UpdateAgentOptions([.. _filters.AgentOptions, option]);
        }

        _filters.Agent = option;
        GoToPage(PageId.Sessions);
    }

    /// <summary>
    /// D-011 项目排行行点击 → 会话页带该项目筛选（右栏撤除定案：改走全局 Project 筛选——
    /// 项目维度自此有全局宿主，落地后顶栏可见、「全部项目」可复位）。状态先写后导航，
    /// 会话页首查即带上筛选。目标项目不在选项清单（启动期快照缺新项目）时如实补入，
    /// 不静默丢弃跳转（无界超集契约同 OpenSessionsForAgent）。
    /// </summary>
    private void OpenSessionsForProject(string projectPath, string? label)
    {
        var option = _filters.ProjectOptions.FirstOrDefault(o => o.Path == projectPath);
        if (option is null)
        {
            option = new ProjectFilterOption(projectPath, label ?? projectPath);
            _filters.UpdateProjectOptions([.. _filters.ProjectOptions, option]);
        }

        _filters.Project = option;
        GoToPage(PageId.Sessions);
    }

    /// <summary>
    /// 模型统计页右键「新增此模型」→ 数据与计价页打开「新增模型」弹层并预填 Model ID。
    /// 先备好数据与计价单例的表单状态再导航（OnNavigatedTo 重建的是数据源表 / 目录行 / 候选清单，
    /// 不触碰表单与弹层状态），预填不会被打掉。
    /// </summary>
    public void OpenAddModelFor(string modelName)
    {
        DataPricing.PrepareAddModel(modelName);
        GoToPage(PageId.DataPricing);
    }

    /// <summary>
    /// 模型统计页右键「添加映射」→ 数据与计价页预填「原始模型名」，导航落地后由视图消费
    /// 揭示请求（滚动到映射区 + 聚焦规范名输入框，见 DataPricingViewModel.HasPendingAliasReveal）。
    /// </summary>
    public void OpenAddMappingFor(string modelName)
    {
        DataPricing.PrepareAddMapping(modelName);
        GoToPage(PageId.DataPricing);
    }

    /// <summary>
    /// 分享海报请求 → 外壳（MainWindow 订阅本事件开对话框）。总览页页头按钮只走到这里，
    /// 页面 VM 与外壳层之间保持单向依赖。
    /// </summary>
    private void RequestSharePoster() => SharePosterRequested?.Invoke();

    /// <summary>
    /// 按当前全局筛选备好海报数据与对话框 VM（开窗首轮查询失败弹 toast 并返回 null，不静默）。
    /// 对话框 VM 与本外壳共享同一 <see cref="FilterStateService"/>（同一实例即双向同步）：对话框里
    /// 改筛选 = 改全局，防抖后经 <see cref="LoadPosterBundleAsync"/> 重查重建预览，关窗后保留改动。
    /// 四个选项（样式/版式/主题/雾化）不改变查询结果，只有版面与展示形态不同——重绘不重查。
    /// </summary>
    public async Task<SharePosterDialogViewModel?> CreateSharePosterDialogAsync()
    {
        SharePosterDataBundle bundle;
        try
        {
            bundle = await LoadPosterBundleAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _toastService.Show(string.Format(Translations.Instance.SharePosterOpenFailedFormat, ex.Message));
            return null;
        }

        // 五个选项的起值 = 上次在对话框里的选择（选项即存，见 Settings.ApplySharePosterLastUsed）；
        // 样式从未选过（新用户/旧 settings.json）才跟随范围，与解耦前的首启观感一致。版式按样式
        // 记忆（修订十一）：样式自己的记忆整表交给 VM，缺项样式由 DefaultSharePosterLayout 兜底。
        // 模型图标走目录解析器（用户自定义头像也生效）；选项即存回写设置页单例（落盘由它统一走）。
        return new SharePosterDialogViewModel(
            bundle,
            ResolveInitialPosterStyle(Settings.DefaultSharePosterStyle, bundle.RangeStart, bundle.RangeEnd),
            Settings.DefaultSharePosterLayout,
            Settings.DefaultSharePosterTheme,
            Settings.DefaultSharePosterProjectMask,
            Settings.DefaultSharePosterMargin,
            styleLayouts: Settings.DefaultSharePosterStyleLayouts,
            _filters,
            TimePicker,
            ct => LoadPosterBundleAsync(ct),
            _avatars is null ? null : _avatars.Resolve,
            choices => Settings.ApplySharePosterLastUsed(choices),
            agentIcons: _agentIcons);
    }

    /// <summary>
    /// 备齐一轮海报数据（抛异常语义，调用方决定失败怎么呈现）。单日范围补一次小时分布
    /// （与总览页 D-027 同源）：总览样式的单日海报把趋势图切到小时形态，查询范围收口到解析出的
    /// 那一天——「全部时间」这类无界筛选落到单日时，也只查那天的 0..23 桶，不把多天混进同一组
    /// 小时桶。失败不挡整轮：小时数据缺位时趋势图回落日序列形态。时段节律矩阵恒查（样式与范围
    /// 解耦：任何范围都可能切到它），失败同样不挡整轮、矩阵如实空场。
    /// </summary>
    private async Task<SharePosterDataBundle> LoadPosterBundleAsync(CancellationToken ct)
    {
        var filter = GlobalFilterMapper.Build(_filters);
        var snapshot = await _usageQuery.GetOverviewSnapshotAsync(filter, ct);

        var (start, end) = ResolvePosterRange(filter, snapshot.Daily, DateOnly.FromDateTime(DateTime.Today));
        var hourly = start == end ? await LoadHourlyForPosterAsync(filter, start, ct) : null;
        var hourlyCutoff = hourly is null
            ? null
            : OverviewViewModel.ResolveHourlyCutoffHour(UsageQueryFilter.FormatDay(end), DateTimeOffset.Now);
        var weeklyRhythm = await LoadWeeklyRhythmForPosterAsync(filter, ct);

        // 总量取同一份 KPI 聚合（维度行合计可能与 KPI 不等：空键 / 分解粒度行会被跳过）。
        return new SharePosterDataBundle(
            start,
            end,
            snapshot.Daily,
            snapshot.Agents,
            snapshot.Models,
            snapshot.Projects,
            snapshot.Kpi.SessionCount,
            snapshot.Kpi,
            hourly,
            hourlyCutoff,
            weeklyRhythm);
    }

    /// <summary>海报用的星期 × 小时节律矩阵：维度筛选照搬全局筛选，时间范围即当前筛选窗口。</summary>
    private async Task<WeeklyRhythmResult?> LoadWeeklyRhythmForPosterAsync(UsageQueryFilter filter, CancellationToken ct)
    {
        try
        {
            return await _usageQuery.GetWeeklyRhythmAsync(NarrowPosterFilter(filter, filter.FromDay, filter.ToDay), ct);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>海报用的单日小时分布：维度筛选照搬全局筛选，时间范围钉死到那一天。
    /// 与总览页同口径走 <see cref="Tokenmetry.Core.Abstractions.IUsageQueryService.GetHourlyUsageDistributionAsync"/>
    /// （按用量发生时间归桶；旧数据自动退回会话开始归因），海报趋势与 KPI 不再各算一套。</summary>
    private async Task<HourlyDistributionResult?> LoadHourlyForPosterAsync(
        UsageQueryFilter filter, DateOnly day, CancellationToken ct)
    {
        try
        {
            return await _usageQuery.GetHourlyUsageDistributionAsync(
                NarrowPosterFilter(filter, UsageQueryFilter.FormatDay(day), UsageQueryFilter.FormatDay(day)), ct);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 海报补查（小时分布 / 节律矩阵）的筛选（纯函数）：时间窗口换成 caller 给的端点，
    /// 其余维度（Agent/Model/Project/设备/宿主）原样照搬——补查必须与主快照同口径，
    /// 否则选了设备/宿主后，这两张图仍会把别的设备/宿主算进来。
    /// </summary>
    internal static UsageQueryFilter NarrowPosterFilter(UsageQueryFilter filter, string? fromDay, string? toDay) =>
        new()
        {
            FromDay = fromDay,
            ToDay = toDay,
            Agent = filter.Agent,
            Model = filter.Model,
            Project = filter.Project,
            Device = filter.Device,
            Host = filter.Host,
        };

    /// <summary>
    /// 对话框样式的起值（纯函数）：上次在对话框里选过的样式直接接着用（选项即存）；null =
    /// 从未选过（新用户/旧 settings.json）才跟随范围——单日 → 信息卡，多日 → 总览。
    /// </summary>
    internal static SharePosterStyle ResolveInitialPosterStyle(
        SharePosterStyle? lastUsed, DateOnly start, DateOnly end) =>
        lastUsed ?? (start == end ? SharePosterStyle.Tray : SharePosterStyle.Overview);

    /// <summary>
    /// 海报时间范围（纯函数）：优先用筛选的双端；「全部时间」这类无界窗口退到日序列里首/末个
    /// 有数据的日期（海报文件名与"单日与否"都需要一对具体日期，伪造今天会谎报范围）。
    /// 两端都没有数据时回落今天（导出仍可用，只是范围如实为一天）。
    /// </summary>
    internal static (DateOnly Start, DateOnly End) ResolvePosterRange(
        UsageQueryFilter filter, IReadOnlyList<DailyUsagePoint> daily, DateOnly today)
    {
        var dataDays = daily.Where(d => d.HasData).ToList();
        var startBound = UsageQueryFilter.ParseDay(filter.FromDay);
        var endBound = UsageQueryFilter.ParseDay(filter.ToDay);
        var dataStart = dataDays.Count > 0 ? UsageQueryFilter.ParseDay(dataDays[0].Day) : null;
        var dataEnd = dataDays.Count > 0 ? UsageQueryFilter.ParseDay(dataDays[^1].Day) : null;

        var start = startBound ?? dataStart ?? today;
        var end = endBound ?? dataEnd ?? today;

        // 只有单边有界时不交换端点（交换会造出一个用户没选过、中间也没有数据的区间）：
        // 数据落在边界之外就收口成单日，让海报如实显示"这个范围内没有用量"。
        if (end < start)
        {
            if (endBound is null)
            {
                end = start;
            }
            else if (startBound is null)
            {
                start = end;
            }
            else
            {
                (start, end) = (end, start); // 双端都显式给出（映射层已做过一次换序，这里是防御）
            }
        }

        return (start, end);
    }

    /// <summary>顶部栏设置入口：导航到设置页（应用偏好；数据源与计价在数据与计价页）。</summary>
    [RelayCommand]
    private void OpenSettings()
    {
        SelectedNavigation = NavigationItems.First(i => i.Page.Id == PageId.Settings);
    }

    /// <summary>导航到指定页（右栏"查看全部"等外壳内跳转用）。</summary>
    [RelayCommand]
    private void GoToPage(PageId page)
    {
        SelectedNavigation = NavigationItems.First(i => i.Page.Id == page);
    }

    /// <summary>
    /// 顶栏手动刷新（⟳ 按钮）：经容器内同一 <see cref="BackgroundRefreshService"/> 单飞槽触发一轮
    /// 采集刷新——与定时器 / 托盘「立即刷新」/ 数据与计价页重扫同一合并语义（在跑的轮次直接并入等待，
    /// 不重复扫描）。触发即回写顶栏"正在扫描本地数据…"（状态灯绿），轮次结束的状态回写由
    /// BackgroundRefreshWiring 统一完成（NoteDataRefreshed / NoteDataSourceStatus / 页面重查），
    /// 本命令不重复维护终态。未接线（测试构造未注入刷新服务）时如实 no-op。
    /// </summary>
    [RelayCommand]
    private async Task RefreshDataAsync()
    {
        if (_refreshService is null)
        {
            return;
        }

        NoteDataSourceStatus("refreshing");
        await _refreshService.TriggerRefreshAsync();
    }

    /// <summary>
    /// 启动数据初始化（App.OnFrameworkInitializationCompleted 调用，fire-and-forget）：
    /// 无论库内有无数据，进程打开就立即触发一轮采集刷新（定时器首跑要等一个完整间隔）；
    /// 顶栏即时切到"正在扫描"反馈——原先整个首轮期间停留在"启动中…"且毫无可见进展，
    /// 首启用户只能手动点刷新（本轮不再静默）。
    /// <para>探测到 facts 库完全无数据（首次使用）时挂全窗口"正在初始化"遮罩
    /// （<see cref="IsInitializingData"/>），本轮结束（成功 / no data / error 均然）摘除：
    /// 成功由接线层页面重查填入数据；无数据与失败由顶栏状态灯如实呈现，遮罩不掩盖终态。
    /// 探测本身失败（查询抛错）按"未知"处理——不挂遮罩但照常刷新，宁可不遮罩不误挡。</para>
    /// 未注入刷新服务（测试 7 参构造）时如实 no-op。
    /// </summary>
    public async Task BeginStartupDataRefreshAsync()
    {
        if (_refreshService is null)
        {
            return;
        }

        NoteDataSourceStatus("refreshing");
        if (await ProbeStoreEmptyAsync())
        {
            IsInitializingData = true;
        }

        try
        {
            await _refreshService.TriggerRefreshAsync();
        }
        finally
        {
            IsInitializingData = false;
        }
    }

    /// <summary>
    /// facts 库无数据探测（启动路径专用）：无界日序列只返回实际有数据的日期（IUsageQueryService
    /// 契约），空集即库内完全无 usage facts。查询在线程池执行——SQLite 聚合的同步段不上 UI 线程，
    /// 避免大库首屏卡顿；续体回到 UI 上下文，调用方的属性回写保持 UI 线程亲和。
    /// 失败返回 false（= 不挂遮罩），异常落最小诊断日志（stderr，同 LoadAgentOptionsAsync 约定）。
    /// </summary>
    private async Task<bool> ProbeStoreEmptyAsync()
    {
        try
        {
            var series = await Task.Run(() => _usageQuery.GetDailySeriesAsync(new UsageQueryFilter()));
            return series.Count == 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Tokenmetry] 启动数据探测失败（不显示初始化遮罩）：{ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 后台数据刷新完成时更新顶部栏"最近更新"时间戳（可能由定时器线程调用，内部 marshal 到 UI 线程）。
    /// TODO(I-028/D-006)：刷新成败与最后数据时间应来自查询/采集服务的真实状态，而非刷新动作时间。
    /// </summary>
    public void NoteDataRefreshed()
    {
        RunOnUIThread(() =>
        {
            _lastRefreshedAt = DateTimeOffset.Now;
            OnPropertyChanged(nameof(LastUpdatedText));
            OnPropertyChanged(nameof(DataStatusSummaryText));
            OnPropertyChanged(nameof(DataStatusTooltip));
        });
    }

    /// <summary>
    /// A-12：由 BackgroundRefreshWiring 每轮回写采集状态（DashboardViewModel.Status 语义：
    /// ok / refreshing / no data / error / loading），驱动顶栏状态文案与状态灯颜色。
    /// 可能由定时器/线程池线程调用，内部 marshal 到 UI 线程。
    /// </summary>
    public void NoteDataSourceStatus(string status)
    {
        var level = status switch
        {
            "error" => "error",
            "no data" => "warn",
            _ => "ok",
        };
        RunOnUIThread(() =>
        {
            _dataStatusCode = status;
            DataStatusLevel = level;
            OnPropertyChanged(nameof(DataStatusText));
            OnPropertyChanged(nameof(DataStatusSummaryText));
            OnPropertyChanged(nameof(DataStatusTooltip));
        });
    }

    /// <summary>
    /// 后台采集刷新轮次完成后重查当前页面：页面 VM 只在导航 / 全局筛选变化时查询，
    /// 不重查则扫描入库后可见页面停留在旧数据（手动刷新按钮的可见效果依赖本回调）。
    /// 由接线层线程池线程调用，内部 marshal 到 UI 线程（页面 VM 按 UI 线程亲和设计）。
    /// 重查经各页 <see cref="IDataRefreshAware.OnDataRefreshedAsync"/>（LoadAsync 序号防护保证
    /// 并发安全）；数据与计价页不实现该接口（数据源表由重扫路径与 OnNavigatedTo 重建）。
    /// </summary>
    public void RefreshCurrentPageData()
    {
        RunOnUIThread(() =>
        {
            // 采集入库后密度快照也过期：面板开着则重查，关着只清缓存（下次打开再查）。
            TimePicker.InvalidateTimelineSnapshot();
            if (CurrentPage is IDataRefreshAware refreshable)
            {
                _ = refreshable.OnDataRefreshedAsync();
            }
        });
    }

    private static void RunOnUIThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }

    /// <summary>
    /// 外壳 VM 释放：退订全局筛选 / 语言切换，清空分享海报请求，释放时间选择器与更新横幅，
    /// 并释放当前页（Settings / DataPricing 是 DI 单例，不属于外壳生命周期）。
    /// 幂等，窗口关闭与 App 退出路径可重复调用。
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _filters.PropertyChanged -= OnFiltersPropertyChanged;
        Translations.Instance.PropertyChanged -= OnTranslationsPropertyChanged;
        SharePosterRequested = null;
        TimePicker.Dispose();
        UpdateBanner.Dispose();
        if (CurrentPage is IDisposable disposable
            && CurrentPage is not SettingsViewModel
            && CurrentPage is not DataPricingViewModel)
        {
            disposable.Dispose();
        }
    }
}
