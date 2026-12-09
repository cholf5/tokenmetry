namespace Tokenmetry.Cli.Daemon;

using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Sync;
using Tokenmetry.Infrastructure.Configuration;
using Tokenmetry.Infrastructure.Sync;

/// <summary>
/// daemon 主循环（设计 §6.2）：重载设置 → 采集 → 按退避窗口同步 → 刷状态快照。
/// 所有入口（定时轮 / 控制 socket 的 scan、sync）共用同一个 <see cref="_singleFlight"/>：
/// 同一时刻只允许一轮采集/同步，避免两条采集管道并发 reconcile 产生丢行、双份整份快照。
/// </summary>
public sealed class DaemonRunner
{
    private readonly AppPaths _paths;
    private readonly IUsageStore _store;
    private readonly Func<CancellationToken, Task<ScanOutcome>> _scan;
    private readonly Func<CancellationToken, Task<SyncRunResult?>> _sync;
    private readonly DaemonState _state;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _interval;
    private readonly TextWriter _log;
    private readonly DaemonSettingsReloader _reloader;
    private readonly Action<AppSettings>? _settingsChanged;
    private readonly SemaphoreSlim _singleFlight = new(1, 1);

    private AppSettings _settings;
    private int _consecutiveFailures;
    private DateTimeOffset? _nextSyncDueUtc;

    public DaemonRunner(
        AppPaths paths,
        IUsageStore store,
        AppSettings initialSettings,
        Func<CancellationToken, Task<ScanOutcome>> scan,
        Func<CancellationToken, Task<SyncRunResult?>> sync,
        DaemonState state,
        Func<DateTimeOffset> clock,
        TimeSpan interval,
        TextWriter log,
        Action<AppSettings>? settingsChanged = null)
    {
        _paths = paths;
        _store = store;
        _settings = initialSettings;
        _scan = scan;
        _sync = sync;
        _state = state;
        _clock = clock;
        _interval = interval;
        _log = log;
        _settingsChanged = settingsChanged;
        _reloader = new DaemonSettingsReloader(paths, log);
    }

    /// <summary>当前生效配置（控制 socket 与 worker 共享）。</summary>
    public AppSettings Settings => _settings;

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RunIterationAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.WriteLine($"[daemon] iteration failed: {ex.GetType().Name}: {ex.Message}");
            }

            try
            {
                // 每轮按当前（可能刚热重载的）RefreshMinutes 排下一轮；配置改动无需重启 daemon。
                var delay = _settings.RefreshMinutes >= 1
                    ? TimeSpan.FromMinutes(_settings.RefreshMinutes)
                    : _interval;
                await Task.Delay(delay, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public async Task RunIterationAsync(CancellationToken ct)
    {
        await _singleFlight.WaitAsync(ct);
        try
        {
            await ReloadAsync(ct);
            await ScanCoreAsync(ct);

            var now = _clock();
            if (_nextSyncDueUtc is null || now >= _nextSyncDueUtc)
            {
                await SyncCoreAsync(now, ct, rethrow: false);
            }

            await UpdateCursorAsync(ct);
        }
        finally
        {
            _singleFlight.Release();
        }
    }

    /// <summary>控制 socket 的 scan：与定时轮互斥，只跑采集。</summary>
    public async Task<ScanOutcome> RunScanNowAsync(CancellationToken ct)
    {
        await _singleFlight.WaitAsync(ct);
        try
        {
            await ReloadAsync(ct);
            var outcome = await ScanCoreAsync(ct);
            await UpdateCursorAsync(ct);
            return outcome;
        }
        finally
        {
            _singleFlight.Release();
        }
    }

    /// <summary>控制 socket 的 sync：与定时轮互斥，忽略退避（用户显式要求），失败向上抛。</summary>
    public async Task<SyncRunResult?> RunSyncNowAsync(CancellationToken ct)
    {
        await _singleFlight.WaitAsync(ct);
        try
        {
            await ReloadAsync(ct);
            var result = await SyncCoreAsync(_clock(), ct, rethrow: true);
            await UpdateCursorAsync(ct);
            return result;
        }
        finally
        {
            _singleFlight.Release();
        }
    }

    private async Task ReloadAsync(CancellationToken ct)
    {
        var previousEndpoint = _settings.SyncEndpoint;
        var previousToken = _settings.SyncToken;
        _settings = await _reloader.ReloadAsync(_settings, ct);
        _settingsChanged?.Invoke(_settings);

        // 换中继/换账号后立刻重试一轮：否则之前 401 累积的退避会把新凭据压到最多 60 分钟。
        if (!string.Equals(previousEndpoint, _settings.SyncEndpoint, StringComparison.Ordinal)
            || !string.Equals(previousToken, _settings.SyncToken, StringComparison.Ordinal))
        {
            _consecutiveFailures = 0;
            _nextSyncDueUtc = null;
        }
    }

    private async Task<ScanOutcome> ScanCoreAsync(CancellationToken ct)
    {
        var scan = await _scan(ct);
        var deviceId = await _store.GetLocalDeviceIdAsync(ct);
        var deviceName = await _store.GetLocalDeviceNameAsync(ct);
        _state.Update(current => current with
        {
            DataDirectory = _paths.AppDataDirectory,
            DeviceId = deviceId,
            DeviceName = deviceName,
            LastScanAtUtc = scan.StartedAtUtc,
            LastScanMs = scan.Duration.TotalMilliseconds,
            LastScanSummaries = scan.DailySummaries,
            UsageFactRows = scan.UsageFactRows,
            SessionFactRows = scan.SessionFactRows,
        });
        return scan;
    }

    private async Task<SyncRunResult?> SyncCoreAsync(DateTimeOffset now, CancellationToken ct, bool rethrow)
    {
        try
        {
            var result = await _sync(ct);
            _consecutiveFailures = 0;
            _nextSyncDueUtc = now.Add(SyncInterval(0));
            _state.Update(current => current with
            {
                LastSyncAtUtc = now,
                LastSyncSummary = Describe(result),
                LastSyncError = null,
                RelayVersion = result?.ServerVersion ?? current.RelayVersion,
                SnapshotRejected = result?.SnapshotRejected ?? false,
            });
            return result;
        }
        catch (Exception ex)
        {
            _consecutiveFailures++;
            _nextSyncDueUtc = now.Add(SyncInterval(_consecutiveFailures));
            _state.Update(current => current with
            {
                LastSyncAtUtc = now,
                LastSyncError = $"{ex.GetType().Name}: {ex.Message}",
            });
            _log.WriteLine($"[daemon] sync failed ({_consecutiveFailures}): {ex.Message}");
            if (rethrow)
            {
                throw;
            }

            return null;
        }
    }

    private async Task UpdateCursorAsync(CancellationToken ct)
    {
        var (lastPushedAt, lastPullSeq) = await _store.GetSyncCursorAsync(ct);
        _state.Update(current => current with
        {
            LastPushedAt = lastPushedAt,
            LastPullSeq = lastPullSeq,
        });
    }

    private TimeSpan SyncInterval(int failures) => failures == 0
        ? TimeSpan.FromMinutes(Math.Max(1, _settings.RefreshMinutes))
        : TimeSpan.FromMinutes(Math.Min(60, failures * 2));

    private static string? Describe(SyncRunResult? result) => result is null
        ? null
        : $"pushed {result.PushedUsage} usage / {result.PushedSessions} sessions, "
          + $"pulled {result.PulledUsage} usage / {result.PulledSessions} sessions";
}
