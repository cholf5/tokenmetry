namespace Tokenmetry.Cli.Daemon;

using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Sync;
using Tokenmetry.Infrastructure.Sync;

/// <summary>设备注册钩子（中继专属流程，不进 <see cref="ISyncBackend"/>，同 relay 设计 A5）。</summary>
public delegate Task DeviceRegistrar(ISyncBackend backend, CancellationToken ct);

public static class DeviceRegistration
{
    /// <summary>中继设备注册幂等；非 Relay 后端（测试替身 / 社区实现）跳过。</summary>
    public static async Task EnsureAsync(ISyncBackend backend, IUsageStore store, CancellationToken ct)
    {
        if (backend is not RelaySyncBackend relay)
        {
            return;
        }

        var deviceId = await store.GetLocalDeviceIdAsync(ct);
        var name = await store.GetLocalDeviceNameAsync(ct);
        await relay.RegisterDeviceAsync(deviceId, name, ct);
    }
}

/// <summary>
/// 无头同步 worker（设计 §4.4）：只负责"配置就绪判定 + backend 缓存/重建 + 注册 + 跑一轮"。
/// 游标、快照闸门、A13 全部在 <see cref="SyncEngine"/>；失败向上抛，由 daemon 统一退避。
/// </summary>
public sealed class DaemonSyncWorker(
    IUsageStore store,
    Func<AppSettings> settingsProvider,
    Func<ISyncBackend?> backendFactory,
    DeviceRegistrar registrar,
    Func<DateTimeOffset> clock)
{
    private ISyncBackend? _backend;
    private string? _backendKey;
    private bool _registered;
    private string? _registeredName;

    public SyncRunResult? LastRun { get; private set; }

    public DateTimeOffset? LastAttemptUtc { get; private set; }

    public string? LastError { get; private set; }

    public bool IsConfigured
    {
        get
        {
            var settings = settingsProvider();
            return settings.SyncEnabled
                && !string.IsNullOrWhiteSpace(settings.SyncEndpoint)
                && !string.IsNullOrWhiteSpace(settings.SyncToken);
        }
    }

    public async Task<SyncRunResult?> RunOnceAsync(CancellationToken ct)
    {
        var settings = settingsProvider();
        if (!settings.SyncEnabled
            || string.IsNullOrWhiteSpace(settings.SyncEndpoint)
            || string.IsNullOrWhiteSpace(settings.SyncToken))
        {
            return null;
        }

        var backend = ResolveBackend(settings);
        if (backend is null)
        {
            return null;
        }

        LastAttemptUtc = clock();
        try
        {
            if (!_registered || !string.Equals(
                    _registeredName, await store.GetLocalDeviceNameAsync(ct), StringComparison.Ordinal))
            {
                await registrar(backend, ct);
                _registered = true;
                _registeredName = await store.GetLocalDeviceNameAsync(ct);
            }

            var engine = new SyncEngine(store, () => backend);
            var result = await engine.RunOnceAsync(ct);
            LastRun = result;
            LastError = null;
            return result;
        }
        catch (Exception ex)
        {
            LastError = $"{ex.GetType().Name}: {ex.Message}";
            throw;
        }
    }

    private ISyncBackend? ResolveBackend(AppSettings settings)
    {
        var key = $"{settings.SyncEndpoint}\n{settings.SyncToken}";
        if (_backend is not null && string.Equals(_backendKey, key, StringComparison.Ordinal))
        {
            return _backend;
        }

        (_backend as IDisposable)?.Dispose();
        _backend = backendFactory();
        _backendKey = key;
        _registered = false;
        _registeredName = null;
        return _backend;
    }
}
