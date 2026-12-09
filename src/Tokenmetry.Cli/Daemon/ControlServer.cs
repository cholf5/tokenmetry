namespace Tokenmetry.Cli.Daemon;

using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Tokenmetry.Cli.Output;

/// <summary>
/// 本地控制 socket（设计 §8）：Unix domain socket，一行 JSON 请求/响应，不引入 Kestrel。
/// 陈旧 socket 只在"连不上"时删除；已有活跃监听者时拒绝重复 bind。
/// </summary>
public static class ControlServer
{
    public static Socket Bind(string socketPath)
    {
        var directory = Path.GetDirectoryName(socketPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (File.Exists(socketPath))
        {
            if (CanConnect(socketPath))
            {
                throw new IOException($"Control socket is already in use: {socketPath}");
            }

            File.Delete(socketPath);
        }

        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(socketPath));
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(socketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            listener.Listen(16);
            return listener;
        }
        catch
        {
            listener.Dispose();
            throw;
        }
    }

    public static async Task RunAsync(
        Socket listener,
        Func<ControlRequest, CancellationToken, Task<ControlResponse>> handler,
        CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Socket connection;
            try
            {
                connection = await listener.AcceptAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException) when (ct.IsCancellationRequested)
            {
                break;
            }

            try
            {
                // 并发处理：一次长时间的 scan/sync 不能堵住 status；单连接异常就地吞掉。
                _ = HandleConnectionAsync(connection, handler, ct);
            }
            catch (Exception)
            {
                connection.Dispose();
            }
        }
    }

    private static async Task HandleConnectionAsync(
        Socket connection,
        Func<ControlRequest, CancellationToken, Task<ControlResponse>> handler,
        CancellationToken ct)
    {
        try
        {
            await HandleAsync(connection, handler, ct);
        }
        catch (Exception)
        {
            // 单条连接的坏请求不能拖垮 daemon；调用方经 status/日志观察。
        }
        finally
        {
            connection.Dispose();
        }
    }

    private static async Task HandleAsync(
        Socket connection,
        Func<ControlRequest, CancellationToken, Task<ControlResponse>> handler,
        CancellationToken ct)
    {
        using var stream = new NetworkStream(connection, ownsSocket: false);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);

        // 同一用户也可能有挂死客户端（连上不发换行）；请求行读 10 秒超时，不能占住连接直到关机。
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        readCts.CancelAfter(TimeSpan.FromSeconds(10));
        string? line;
        try
        {
            line = await reader.ReadLineAsync(readCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return;
        }

        ControlResponse response;
        try
        {
            var request = line is null
                ? null
                : JsonSerializer.Deserialize(line, ControlJsonContext.Default.ControlRequest);
            if (request is null)
            {
                response = new ControlResponse(false, "Empty request.", null);
            }
            else if (request.Version != ControlProtocol.Version)
            {
                response = new ControlResponse(false, $"Unsupported protocol version {request.Version}.", null);
            }
            else
            {
                response = await handler(request, ct);
            }
        }
        catch (Exception ex)
        {
            response = new ControlResponse(false, ex.Message, null);
        }

        var payload = Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(response, ControlJsonContext.Default.ControlResponse) + "\n");
        await stream.WriteAsync(payload, ct);
        await stream.FlushAsync(ct);
    }

    private static bool CanConnect(string socketPath)
    {
        using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            probe.Connect(new UnixDomainSocketEndPoint(socketPath));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
