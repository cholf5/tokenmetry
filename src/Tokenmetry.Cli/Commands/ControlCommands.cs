namespace Tokenmetry.Cli.Commands;

using Tokenmetry.Cli.Daemon;
using Tokenmetry.Infrastructure.Configuration;

/// <summary>控制通道的共用调用：连不上 / 超时都按"控制通道不可用"处理，由调用方用实例锁判真伪。</summary>
internal static class ControlCommands
{
    public static async Task<ControlResponse?> TrySendAsync(
        AppPaths paths, string command, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            return await ControlClient.TrySendAsync(
                SocketPath.Resolve(paths),
                new ControlRequest(ControlProtocol.Version, command),
                timeout,
                ct);
        }
        catch (TimeoutException)
        {
            return null;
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
