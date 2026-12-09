namespace Tokenmetry.Cli.Tests.Daemon;

using System.Net.Sockets;
using Tokenmetry.Cli.Daemon;

public sealed class ControlCommandTests
{
    [Fact]
    public async Task Status_WhenLockHeldButSocketMissing_ReturnsError()
    {
        if (!Socket.OSSupportsUnixDomainSockets)
        {
            return;
        }

        var (app, paths, _, stderr) = TestApp.Create();
        Directory.CreateDirectory(paths.AppDataDirectory);
        using var held = InstanceLock.TryAcquire(paths);

        var code = await app.RunAsync(["status"], CancellationToken.None);

        Assert.Equal(1, code);
        Assert.Contains("control", stderr.ToString(), StringComparison.OrdinalIgnoreCase);
    }
}
