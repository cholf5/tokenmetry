namespace Tokenmetry.Cli.Output;

using System.Text.Json.Serialization;
using Tokenmetry.Cli.Daemon;
using Tokenmetry.Infrastructure.Sync;
/// <summary>CLI JSON 输出 / 控制 socket 载荷的 source-gen 上下文（AOT/裁剪无反射）。</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true)]
[JsonSerializable(typeof(DailyReportDto))]
[JsonSerializable(typeof(SummaryDto))]
[JsonSerializable(typeof(DimensionReportDto))]
[JsonSerializable(typeof(SessionReportDto))]
[JsonSerializable(typeof(HourlyReportDto))]
[JsonSerializable(typeof(TodayDto))]
[JsonSerializable(typeof(OfflineStatusDto))]
[JsonSerializable(typeof(DoctorReportDto))]
[JsonSerializable(typeof(ScanOutcome))]
[JsonSerializable(typeof(DaemonStatusSnapshot))]
[JsonSerializable(typeof(SyncRunResult))]
internal sealed partial class CliJsonContext : JsonSerializerContext;
