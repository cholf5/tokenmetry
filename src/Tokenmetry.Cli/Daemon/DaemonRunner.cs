namespace Tokenmetry.Cli.Daemon;

using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Sync;
using Tokenmetry.Infrastructure.Configuration;
using Tokenmetry.Infrastructure.Sync;

/// <summary>
/// daemon 主循环（设计 §6.2）：重载设置 → 采集 → 按退避窗口同步 → 刷状态快照。
/// 同步失败不打断采集；扫描失败由 <see cref="RunAsync"/> 捕获并记录，进程继续常驻。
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

    /// <summary>当前生效配置（控制 socket 的 reload/scan/sync 与 worker 共享）。</summary>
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
            _settings = await _reloader.ReloadAsync(_settings, ct);
            _settingsChanged?.Invoke(_settings);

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

            var now = _clock();
            if (_nextSyncDueUtc is null || now >= _nextSyncDueUtc)
            {
                await RunSyncAsync(now, ct);
            }

            var (lastPushedAt, lastPullSeq) = await _store.GetSyncCursorAsync(ct);
            _state.Update(current => current with
            {
                LastPushedAt = lastPushedAt,
                LastPullSeq = lastPullSeq,
            });
        }
        finally
        {
            _singleFlight.Release();
        }
    }

    private async Task RunSyncAsync(DateTimeOffset now, CancellationToken ct)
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
        }
    }

    private TimeSpan SyncInterval(int failures) => failures == 0
        ? TimeSpan.FromMinutes(Math.Max(1, _settings.RefreshMinutes))
        : TimeSpan.FromMinutes(Math.Min(60, failures * 2));

    private static string? Describe(SyncRunResult? result) => result is null
        ? null
        : $"pushed {result.PushedUsage} usage / {result.PushedSessions} sessions, "
          + $"pulled {result.PulledUsage} usage / {result.PulledSessions} sessions";
}
