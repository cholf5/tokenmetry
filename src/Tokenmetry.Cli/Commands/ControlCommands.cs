namespace Tokenmetry.Cli.Commands;

using Tokenmetry.Cli.Daemon;
using Tokenmetry.Infrastructure.Configuration;

/// <summary>一次控制调用的结果：Response 为 null 且 TimedOut=false = 没有 daemon 在听。</summary>
internal readonly record struct ControlAttempt(ControlResponse? Response, bool TimedOut);

/// <summary>
/// 控制通道的共用调用：连不上（无监听者）返回 <c>(null, false)</c>；超时返回
/// <c>(null, true)</c>，由命令层如实报告"daemon 可能仍在运行"，不谎称通道不可用。
/// </summary>
internal static class ControlCommands
{
    public const string TimeoutMessage =
        "tkm: control socket timed out; the daemon may still be running.";

    public static async Task<ControlAttempt> TrySendAsync(
        AppPaths paths, string command, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            var response = await ControlClient.TrySendAsync(
                SocketPath.Resolve(paths),
                new ControlRequest(ControlProtocol.Version, command),
                timeout,
                ct);
            return new ControlAttempt(response, false);
        }
        catch (TimeoutException)
        {
            return new ControlAttempt(null, true);
        }
    }
}

/// <summary>配置写完后尝试让常驻 daemon 立即重载；daemon 不在时静默（下一轮自己会重读）。</summary>
internal static class ControlNotifier
{
    public static async Task TryReloadAsync(AppPaths paths, CancellationToken ct)
    {
        try
        {
            await ControlClient.TrySendAsync(
                SocketPath.Resolve(paths),
                new ControlRequest(ControlProtocol.Version, "reload"),
                TimeSpan.FromSeconds(2),
                ct);
        }
        catch (Exception)
        {
            // 通知失败不影响配置已落盘。
        }
    }
}
