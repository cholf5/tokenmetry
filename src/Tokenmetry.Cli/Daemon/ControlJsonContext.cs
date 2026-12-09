namespace Tokenmetry.Cli.Daemon;

using System.Text.Json.Serialization;

/// <summary>
/// 控制帧专用 JSON 上下文：协议是"一行一帧"，必须紧凑（<see cref="CliJsonContext"/> 开了缩进，
/// 多行 JSON 会被按行读取截断）。
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ControlRequest))]
[JsonSerializable(typeof(ControlResponse))]
internal sealed partial class ControlJsonContext : JsonSerializerContext;
