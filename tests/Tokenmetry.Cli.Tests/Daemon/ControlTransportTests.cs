namespace Tokenmetry.Cli.Tests.Daemon;

using System.Net.Sockets;
using Tokenmetry.Cli.Daemon;
using Tokenmetry.Infrastructure.Configuration;

public sealed class ControlTransportTests
{
    [Fact]
    public async Task Socket_RoundTripsStatus()
    {
        if (!Socket.OSSupportsUnixDomainSockets)
        {
            return;
        }

        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), $"tokenmetry-cli-test-{Guid.NewGuid():N}"));
        var path = SocketPath.Resolve(paths);
        using var listener = ControlServer.Bind(path);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = ControlServer.RunAsync(listener, (request, _) =>
            Task.FromResult(new ControlResponse(true, null, $"{{\"echo\":\"{request.Command}\"}}")), cts.Token);

        var response = await ControlClient.TrySendAsync(
            path, new ControlRequest(ControlProtocol.Version, "status"), TimeSpan.FromSeconds(5), cts.Token);

        Assert.NotNull(response);
        Assert.True(response!.Ok);
        Assert.Contains("status", response.PayloadJson);
        cts.Cancel();
        await server;
    }

    [Fact]
    public void Bind_ReplacesStaleSocketFile()
    {
        if (!Socket.OSSupportsUnixDomainSockets)
        {
            return;
        }

        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), $"tokenmetry-cli-test-{Guid.NewGuid():N}"));
        var path = SocketPath.Resolve(paths);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "stale");

        using var listener = ControlServer.Bind(path);

        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Client_ReturnsNullWhenNoServer()
    {
        if (!Socket.OSSupportsUnixDomainSockets)
        {
            return;
        }

        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), $"tokenmetry-cli-test-{Guid.NewGuid():N}"));
        Directory.CreateDirectory(paths.AppDataDirectory);

        var response = await ControlClient.TrySendAsync(
            SocketPath.Resolve(paths), new ControlRequest(ControlProtocol.Version, "status"),
            TimeSpan.FromSeconds(1), CancellationToken.None);

        Assert.Null(response);
    }

    [Fact]
    public async Task ConcurrentRequests_DoNotBlockEachOther()
    {
        if (!Socket.OSSupportsUnixDomainSockets)
        {
            return;
        }

        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), $"tokenmetry-cli-test-{Guid.NewGuid():N}"));
        var path = SocketPath.Resolve(paths);
        using var listener = ControlServer.Bind(path);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var slowEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = ControlServer.RunAsync(listener, async (request, _) =>
        {
            if (request.Command == "slow")
            {
                slowEntered.TrySetResult();
                await release.Task;
            }

            return new ControlResponse(true, null, "{}");
        }, cts.Token);

        var slow = ControlClient.TrySendAsync(
            path, new ControlRequest(ControlProtocol.Version, "slow"), TimeSpan.FromSeconds(5), cts.Token);
        await slowEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var status = await ControlClient.TrySendAsync(
            path, new ControlRequest(ControlProtocol.Version, "status"), TimeSpan.FromSeconds(2), cts.Token);

        Assert.NotNull(status);
        release.SetResult();
        await slow.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await server;
    }

    [Fact]
    public void InstanceLock_IsExclusive()
    {
        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), $"tokenmetry-cli-test-{Guid.NewGuid():N}"));
        Directory.CreateDirectory(paths.AppDataDirectory);

        using var first = InstanceLock.TryAcquire(paths);

        Assert.NotNull(first);
        Assert.Null(InstanceLock.TryAcquire(paths));
        Assert.True(InstanceLock.IsHeld(paths));
    }
}
