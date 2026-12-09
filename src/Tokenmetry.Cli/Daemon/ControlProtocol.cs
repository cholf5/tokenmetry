namespace Tokenmetry.Cli.Daemon;

/// <summary>daemon 控制协议（设计 §8）：一行 JSON 请求 / 一行 JSON 响应。</summary>
public sealed record ControlRequest(int Version, string Command);

public sealed record ControlResponse(bool Ok, string? Error, string? PayloadJson);

public static class ControlProtocol
{
    public const int Version = 1;
}
