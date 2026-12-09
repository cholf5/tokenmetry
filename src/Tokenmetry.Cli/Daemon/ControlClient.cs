namespace Tokenmetry.Cli.Daemon;

using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Tokenmetry.Cli.Output;

/// <summary>控制通道客户端：连不上返回 null（daemon 不在）；超时抛 <see cref="TimeoutException"/>。</summary>
public static class ControlClient
{
    public static async Task<ControlResponse?> TrySendAsync(
        string socketPath,
        ControlRequest request,
        TimeSpan timeout,
        CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

        try
        {
            try
            {
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), timeoutCts.Token);
            }
            catch (SocketException)
            {
                return null;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"Timed out connecting to {socketPath}.");
            }

            using var stream = new NetworkStream(socket, ownsSocket: false);
            var payload = Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(request, ControlJsonContext.Default.ControlRequest) + "\n");
            await stream.WriteAsync(payload, timeoutCts.Token);

            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            var line = await reader.ReadLineAsync(timeoutCts.Token);
            return line is null
                ? null
                : JsonSerializer.Deserialize(line, ControlJsonContext.Default.ControlResponse);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Timed out waiting for {socketPath}.");
        }
    }
}
