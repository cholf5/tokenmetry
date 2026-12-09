namespace Tokenmetry.Cli.Daemon;

/// <summary>daemon 状态快照（<c>tkm status</c> / 控制 socket 的 status 响应）。</summary>
public sealed record DaemonStatusSnapshot(
    int Pid,
    string Version,
    string DataDirectory,
    string DeviceId,
    string DeviceName,
    DateTimeOffset? LastScanAtUtc,
    double? LastScanMs,
    int? LastScanSummaries,
    long UsageFactRows,
    long SessionFactRows,
    DateTimeOffset? LastSyncAtUtc,
    string? LastSyncSummary,
    string? LastSyncError,
    DateTimeOffset? LastPushedAt,
    long LastPullSeq,
    string? RelayVersion,
    bool SnapshotRejected)
{
    public static DaemonStatusSnapshot Empty { get; } = new(
        0, string.Empty, string.Empty, string.Empty, string.Empty,
        null, null, null, 0, 0, null, null, null, null, 0, null, false);
}

/// <summary>线程安全的状态容器：daemon 轮次写、控制 socket 读。</summary>
public sealed class DaemonState
{
    private readonly object _gate = new();
    private DaemonStatusSnapshot _current = DaemonStatusSnapshot.Empty;

    public DaemonStatusSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public void Update(Func<DaemonStatusSnapshot, DaemonStatusSnapshot> mutate)
    {
        lock (_gate)
        {
            _current = mutate(_current);
        }
    }
}
