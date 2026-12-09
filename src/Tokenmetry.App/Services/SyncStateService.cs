using Tokenmetry.Infrastructure.Configuration;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Tokenmetry.App.Common;
using Tokenmetry.App.Localization;
using Tokenmetry.App.Update;
using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Sync;
using Tokenmetry.Infrastructure.Sync;

namespace Tokenmetry.App.Services;

/// <summary>
/// 跨设备同步的应用层装配（relay 设计 §4.6，relay 计划 Task 10）：开关即时生效无需重启，
/// 定时轮询 + 失败指数退避，改名/移除双写（本地存储 + 中继）。
/// <b>线程模型</b>：定时器回调在线程池，RunCoreAsync 以单飞行标志防重入；Changed 事件可能在
/// 任意线程触发，订阅方自行调度到 UI 线程。
/// <b>关闭语义（A12）</b>：停推停拉，本地已拉取的远端行保留；查询面强制本机（GlobalFilterMapper，
/// Task 11 接线）。再开启 = 从上次游标增量续拉。
/// </summary>
public sealed class SyncStateService : IDisposable
{
    private readonly IUsageStore _store;
    private readonly AppSettings _settings;
    private readonly IAppSettingsStore _settingsStore;
    private readonly ISettingsSyncStateStore? _settingsSyncStateStore;
    private readonly Func<string, string, ISyncBackend> _backendFactory;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _timerPeriod;
    private readonly Version _clientVersion;

    private Timer? _timer;
    private ISyncBackend? _backend;
    private int _syncing;
    private int _consecutiveFailures;
    private long _lastAttemptUtcTicks;

    /// <summary>设备清单/同步状态变化（每轮收尾、开关、改名）后触发；订阅方自行调度 UI 线程。弱引用：设置页重建后不被单例钉死。</summary>
    public event Action? Changed
    {
        add => _changed.Add(value);
        remove => _changed.Remove(value);
    }

    private readonly WeakActionEvent _changed = new();

    /// <summary>本轮从远端采纳的设置 key（settings-sync 设计 §5.3）；订阅方自行调度 UI 线程热应用。弱引用：设置页重建后不被单例钉死。</summary>
    public event Action<IReadOnlyList<string>>? SettingsApplied
    {
        add => _settingsApplied.Add(value);
        remove => _settingsApplied.Remove(value);
    }

    private readonly WeakActionEvent<IReadOnlyList<string>> _settingsApplied = new();

    /// <summary>
    /// 首同步待用户裁决的冲突 key（settings-sync 审查 #3；空 = 无冲突）。
    /// 非空期间 runner 不应用、不推送——设置页据此显示三选一面板。
    /// </summary>
    public IReadOnlyList<string> PendingFirstSyncConflictKeys { get; private set; } = Array.Empty<string>();

    /// <summary>是否有首同步冲突待裁决（设置页面板显隐）。</summary>
    public bool HasPendingFirstSyncConflict => PendingFirstSyncConflictKeys.Count > 0;

    public SyncStateService(
        IUsageStore store,
        AppSettings settings,
        IAppSettingsStore settingsStore,
        Func<string, string, ISyncBackend>? backendFactory = null,
        Func<DateTimeOffset>? clock = null,
        TimeSpan? timerPeriod = null,
        ISettingsSyncStateStore? settingsSyncStateStore = null,
        string? clientVersion = null)
    {
        _store = store;
        _settings = settings;
        _settingsStore = settingsStore;
        _settingsSyncStateStore = settingsSyncStateStore;
        // 默认工厂 = 真中继 HTTP 后端；测试注入 fake（EnableAsync 之后才调用，LocalDeviceId 已就绪）。
        _backendFactory = backendFactory ?? new Func<string, string, ISyncBackend>((endpoint, token) => new RelaySyncBackend(
            new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, endpoint, token, LocalDeviceId));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _timerPeriod = timerPeriod ?? TimeSpan.FromSeconds(30);
        _lastAttemptUtcTicks = _clock().UtcTicks;
        // 版本比较基线：默认取应用程序集版本（与更新检查同源）；测试注入固定基线。
        _clientVersion = SyncProtocol.TryParseVersion(clientVersion ?? UpdateChecker.CurrentVersion, out var parsed)
            ? parsed
            : new Version(0, 0, 0);
    }

    /// <summary>同步开关（= settings.SyncEnabled 投影）。</summary>
    public bool IsEnabled => _settings.SyncEnabled;

    /// <summary>本机设备 id（迁移自举，进程内稳定）。</summary>
    public string LocalDeviceId { get; private set; } = string.Empty;

    /// <summary>本机设备名（迁移时抓 MachineName 的初值，可在设置页改）。</summary>
    public string LocalDeviceName { get; private set; } = string.Empty;

    /// <summary>同步进行中标志（设置页状态文案用）。</summary>
    public bool IsSyncing => Volatile.Read(ref _syncing) == 1;

    /// <summary>最近一轮同步结果（null = 从未跑过或上一轮失败）。</summary>
    public SyncRunResult? LastRun { get; private set; }

    /// <summary>最近一轮同步的收尾时刻（无论成败；设置页「上次同步」文案用）。</summary>
    public DateTimeOffset LastRunAtUtc { get; private set; }

    /// <summary>最近一轮的失败原因（null = 上轮成功或从未跑过；设置页错误提示用）。</summary>
    public string? LastError { get; private set; }

    /// <summary>最近一轮 pull 拿到的中继版本（旧中继 / 尚未同步 = null）。</summary>
    public string? RelayVersion { get; private set; }

    /// <summary>中继版本相对客户端的判定（I-056）：设置页据此显示版本行与升级告警。默认 Unknown。</summary>
    public RelayVersionState RelayVersionState { get; private set; }

    /// <summary>
    /// 是否已完成过至少一轮成功 pull（I-056 版本投影用）：「尚未同步」与「同步过但中继不上报版本」
    /// 必须区分——前者不应提示用户去升级中继。启用 / 关闭 / 换中继时复位。
    /// </summary>
    public bool HasCompletedPull { get; private set; }

    /// <summary>启动：装载本机设备 id/名字；开启中则建后端并触发首轮同步。</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        LocalDeviceId = await _store.GetLocalDeviceIdAsync(ct);
        LocalDeviceName = await _store.GetLocalDeviceNameAsync(ct);

        if (_settings.SyncEnabled)
        {
            if (string.IsNullOrEmpty(_settings.SyncEndpoint) || string.IsNullOrEmpty(_settings.SyncToken))
            {
                // 自我修复（审查 #4）：历史 bug 会把持久化 token 覆盖成空串，此后每轮 401；而
                // 「已启用」还会把配置区藏起来，用户无从发现、无从修复。空凭据的启用态不可能成功，
                // 就地降为关闭并写明原因——配置区随关闭态重新可见，用户重填凭据再开启。
                _settings.SyncEnabled = false;
                try
                {
                    await _settingsStore.SaveAsync(_settings, ct);
                }
                catch (Exception)
                {
                    // 落盘失败不影响降级在本进程生效；下次任一设置保存会带上它（调用方是启动期 fire-and-forget）。
                }

                LastError = Translations.Instance.SyncCredentialsRequired;
                _changed.Raise();
                return;
            }

            BuildBackend(_settings.SyncEndpoint, _settings.SyncToken);
            StartTimer();
            _ = RunCoreAsync(ct); // 首轮后台跑，不阻塞启动序列
        }

        _changed.Raise();
    }

    /// <summary>开启同步：持久化配置、建后端、注册本机设备、立即跑一轮并启动定时器。</summary>
    public async Task EnableAsync(string endpoint, string token, CancellationToken ct = default)
    {
        // 服务层同样拒绝空凭据（设置页 VM 只是第一道闸）：空 token 落盘 = 此后每轮 401，
        // 且再没有人提示。非 UI 调用方（官方登录流程之外）也必须走这条拒绝。
        if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(token))
        {
            throw new ArgumentException(Translations.Instance.SyncCredentialsRequired, nameof(token));
        }

        // 换账号/换中继的判定必须在覆盖配置之前：设置同步账面只在真的换了桶时清空——
        // 关闭→再开启（同账号）保留账面，否则断网期间的本地改动会在首同步被远端旧值覆盖。
        var accountChanged = !string.Equals(_settings.SyncEndpoint, endpoint, StringComparison.Ordinal)
            || !string.Equals(_settings.SyncToken, token, StringComparison.Ordinal);

        _settings.SyncEnabled = true;
        _settings.SyncEndpoint = endpoint;
        _settings.SyncToken = token;
        if (accountChanged)
        {
            // 换账号 = 新桶：首同步冲突需要重新裁决（与下方账面清空同一时机）。
            _settings.SettingsSyncFirstSyncPolicy = SettingsSyncFirstSyncPolicies.Unresolved;
        }

        await _settingsStore.SaveAsync(_settings, ct);

        BuildBackend(endpoint, token);
        _consecutiveFailures = 0;
        ClearRelayVersion();

        // 重置同步游标（终审 I5）：Enable 可能指向新中继/新账号（删库重建、轮换 token、切账号）——
        // 旧游标会让全量重推/重拉永不发生，新桶看不到历史。重置后首轮全量 push/pull，
        // 由两端 LWW 幂等消化（A14 值变化检测使重推天然只发有差异的行）。
        await _store.SetSyncCursorAsync(null, null, ct);

        // 设置同步账面（settings-sync 设计 S8）：换账号时清空，新桶的首轮先采纳远端设置；
        // 同账号重开（关→开）保留账面，本地未同步的改动按「本地优先」推上去。
        if (accountChanged && _settingsSyncStateStore is not null)
        {
            await _settingsSyncStateStore.ClearSettingsSyncStateAsync(ct);
        }

        // 注册本机设备（名字沿用本地注册表；A7：启用时刻抓一次，之后不随 hostname 漂移）。
        // 注册/换 token 是中继专属流程（A5）——fake 后端与社区实现无此成员时跳过。
        if (_backend is RelaySyncBackend relay)
        {
            await relay.RegisterDeviceAsync(LocalDeviceId, LocalDeviceName, ct);
        }

        StartTimer();
        await RunCoreAsync(ct);
        _changed.Raise();
    }

    /// <summary>关闭同步（A12）：停定时器、停后端；远端行保留，再开启增量续拉。</summary>
    public async Task DisableAsync(CancellationToken ct = default)
    {
        _settings.SyncEnabled = false;
        await _settingsStore.SaveAsync(_settings, ct);

        StopTimer();
        _backend = null; // G3：关闭后零出站——唯一的出站句柄失效
        ClearRelayVersion();
        _changed.Raise();
        await Task.CompletedTask;
    }

    /// <summary>改名：本地注册表 + 中继（开启时）双写。</summary>
    public async Task RenameDeviceAsync(string name, CancellationToken ct = default)
    {
        await _store.SetLocalDeviceNameAsync(name, ct);
        LocalDeviceName = name;
        if (IsEnabled)
        {
            await _backend!.RenameDeviceAsync(LocalDeviceId, name, ct);
        }

        _changed.Raise();
    }

    /// <summary>
    /// 移除账号下的一台设备：中继解绑（级联清服务端行）+ 本地清其远端副本。
    /// 移除本机 = 注销自身并转未登录态（关同步——本机行是本地采集数据，不清）。
    /// </summary>
    public async Task RemoveDeviceAsync(string deviceId, CancellationToken ct = default)
    {
        if (IsEnabled)
        {
            await _backend!.RemoveDeviceAsync(deviceId, ct);
        }

        if (deviceId == LocalDeviceId)
        {
            await DisableAsync(ct);
            return;
        }

        await _store.DeleteRemoteDeviceDataAsync(deviceId, ct);
        _changed.Raise();
    }

    /// <summary>读本账号排行榜偏好（透传后端；displayName = 生效名：自定义 ?? 默认）。同步未连接时抛 InvalidOperationException。</summary>
    public Task<LeaderboardPreferenceResponse> GetLeaderboardPreferenceAsync(CancellationToken ct = default) =>
        RequireBackend().GetLeaderboardPreferenceAsync(ct);

    /// <summary>提交排行榜偏好（透传后端；返回服务端回显的生效名供 UI 回填）。同步未连接时抛 InvalidOperationException。</summary>
    public async Task<LeaderboardPreferenceResponse> SetLeaderboardPreferenceAsync(LeaderboardPreferenceRequest request, CancellationToken ct = default) =>
        await RequireBackend().SetLeaderboardPreferenceAsync(request, ct);

    /// <summary>排行榜偏好唯一事实源在中继（不落本地 settings.json）——无后端即无意义，直接失败。</summary>
    private ISyncBackend RequireBackend() =>
        _backend ?? throw new InvalidOperationException("Sync is not enabled.");

    /// <summary>立即同步（设置页按钮；未开启时无操作）。</summary>
    public async Task RunNowAsync(CancellationToken ct = default)
    {
        if (!IsEnabled)
        {
            return;
        }

        await RunCoreAsync(ct);
        _changed.Raise();
    }

    /// <summary>
    /// 裁决首同步冲突并立即跑一轮：<see cref="SettingsSyncFirstSyncPolicies.UseRemote"/> = 采纳远端、
    /// <see cref="SettingsSyncFirstSyncPolicies.UseLocal"/> = 把本机值推到远端。第三个选项（本机配置
    /// 不同步）由 UI 直接关闭「同步应用设置」，不经过这里。
    /// </summary>
    public async Task ResolveFirstSyncConflictAsync(string policy, CancellationToken ct = default)
    {
        if (policy is not (SettingsSyncFirstSyncPolicies.UseRemote or SettingsSyncFirstSyncPolicies.UseLocal))
        {
            throw new ArgumentException("Unknown first-sync policy.", nameof(policy));
        }

        _settings.SettingsSyncFirstSyncPolicy = policy;
        await _settingsStore.SaveAsync(_settings, ct);
        await RunCoreAsync(ct);
        _changed.Raise();
    }

    /// <summary>
    /// 账号设备清单（本机在首 + 远端）：设置页设备管理与顶栏设备下拉共用（单一真相源）。
    /// 本机 LastSeenAt 取 default（"本机"不参与最后活跃排序，UI 以名字标记本机）。
    /// </summary>
    public async Task<IReadOnlyList<SyncDeviceInfo>> ListDevicesAsync(CancellationToken ct = default)
    {
        var devices = new List<SyncDeviceInfo>();
        if (!string.IsNullOrEmpty(LocalDeviceId))
        {
            var name = string.IsNullOrWhiteSpace(LocalDeviceName) ? LocalDeviceId : LocalDeviceName;
            devices.Add(new SyncDeviceInfo(LocalDeviceId, name, default));
        }

        devices.AddRange(await _store.GetRemoteDevicesAsync(ct));
        return devices;
    }

    public void Dispose()
    {
        StopTimer();
        (_backend as IDisposable)?.Dispose();
    }

    /// <summary>定时器节流判定（测试经 TimerTickForTests 驱动；internal 供 App.Tests）。</summary>
    internal void TimerTickForTests() => OnTimerTick(null!);

    private void BuildBackend(string endpoint, string token)
    {
        (_backend as IDisposable)?.Dispose();
        _backend = _backendFactory(endpoint, token);
    }

    /// <summary>换中继 / 关闭同步时清空版本状态，避免旧实例的版本行残留。</summary>
    private void ClearRelayVersion()
    {
        RelayVersion = null;
        RelayVersionState = RelayVersionEvaluator.Evaluate(null, _clientVersion);
        HasCompletedPull = false;
    }

    private void StartTimer()
    {
        StopTimer();
        _lastAttemptUtcTicks = _clock().UtcTicks;
        _timer = new Timer(OnTimerTick, null, _timerPeriod, _timerPeriod);
    }

    private void StopTimer()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private void OnTimerTick(object? state)
    {
        try
        {
            if (!IsEnabled || IsSyncing)
            {
                return;
            }

            var interval = _consecutiveFailures == 0
                ? TimeSpan.FromMinutes(Math.Max(1, _settings.RefreshMinutes))
                : TimeSpan.FromMinutes(Math.Min(60, _consecutiveFailures * 2)); // 失败指数退避：次数 ×2 分钟，上限 60
            var lastAttempt = new DateTimeOffset(Volatile.Read(ref _lastAttemptUtcTicks), TimeSpan.Zero);
            if (_clock() - lastAttempt < interval)
            {
                return;
            }

            _ = RunCoreAsync();
        }
        catch
        {
            // 定时器回调不允许异常逃逸（未处理异常崩进程）；失败状态经 RunCoreAsync 记录并 Changed。
        }
    }

    /// <summary>单飞行的一轮同步：成败都记 LastRunAtUtc/LastError，失败计数驱动退避。</summary>
    private async Task<SyncRunResult?> RunCoreAsync(CancellationToken ct = default)
    {
        if (!IsEnabled || Volatile.Read(ref _syncing) == 1)
        {
            return null;
        }

        Volatile.Write(ref _syncing, 1);
        Volatile.Write(ref _lastAttemptUtcTicks, _clock().UtcTicks);
        _changed.Raise();
        try
        {
            var engine = new SyncEngine(_store, () => _backend);
            var result = await engine.RunOnceAsync(ct);

            // 设置同步（settings-sync 设计 §5.2）：同一轮的事实同步完成后跑；独立开关默认关，
            // 关 = 零新增出站。失败向上抛，与事实同步共享退避与 LastError。
            if (_settings.SettingsSyncEnabled && _settingsSyncStateStore is not null)
            {
                var runner = new SettingsSyncRunner(_settings, _settingsSyncStateStore, _settingsStore, () => _backend);
                var outcome = await runner.RunOnceAsync(ct);
                if (outcome.HasConflict)
                {
                    // 首同步冲突：本轮未应用未推送，等设置页三选一（Changed 在 finally 里发出）。
                    PendingFirstSyncConflictKeys = outcome.ConflictKeys;
                }
                else
                {
                    PendingFirstSyncConflictKeys = Array.Empty<string>();
                    if (outcome.Applied.Count > 0)
                    {
                        _settingsApplied.Raise(outcome.Applied);
                    }
                }
            }

            LastRun = result;
            LastRunAtUtc = _clock();

            // 中继版本（I-056）：只在本轮真的 pull 过时更新；失败轮保留上一次已知值，
            // 版本行不会因为一次网络抖动突然变成「未知」。
            if (result is not null)
            {
                HasCompletedPull = true;
                RelayVersion = result.ServerVersion;
                RelayVersionState = RelayVersionEvaluator.Evaluate(RelayVersion, _clientVersion);
            }

            // 整份快照被旧中继拒绝 = 显式错误状态：设置页状态行要说明「推送暂停、升级后自愈」，
            // 不能让用户误以为同步正常。下一轮成功后清空。
            LastError = result is { SnapshotRejected: true }
                ? Translations.Instance.SyncRelaySnapshotRejected
                : null;
            _consecutiveFailures = 0;
            return result;
        }
        catch (Exception ex)
        {
            _consecutiveFailures++;
            LastRunAtUtc = _clock();
            LastError = $"{ex.GetType().Name}: {ex.Message}";
            return null;
        }
        finally
        {
            Volatile.Write(ref _syncing, 0);
            _changed.Raise();
        }
    }
}
