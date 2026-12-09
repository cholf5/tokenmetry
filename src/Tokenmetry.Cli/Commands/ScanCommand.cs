namespace Tokenmetry.Cli.Commands;

using System.Text.Json;
using Tokenmetry.Cli.Daemon;
using Tokenmetry.Cli.Output;
using Tokenmetry.Infrastructure.Configuration;

/// <summary>
/// <c>tkm scan</c>（设计 §7.1）：优先让 daemon 跑（socket），否则在实例锁保护下一次性采集。
/// 锁被占但 socket 不通时如实报控制通道异常。
/// </summary>
public static class ScanCommand
{
    public static async Task<int> RunAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        args.EnsureOnly();
        var paths = env.ResolvePaths(args.Get("data-dir"));

        var attempt = await ControlCommands.TrySendAsync(paths, "scan", TimeSpan.FromMinutes(30), ct);
        if (attempt.TimedOut)
        {
            stderr.WriteLine(ControlCommands.TimeoutMessage);
            return 1;
        }

        var response = attempt.Response;
        if (response is not null)
        {
            if (!response.Ok)
            {
                stderr.WriteLine($"tkm: {response.Error}");
                return 1;
            }

            if (args.GetFlag("json"))
            {
                stdout.WriteLine(response.PayloadJson ?? "null");
                return 0;
            }

            if (response.PayloadJson is { } payload)
            {
                var outcome = JsonSerializer.Deserialize(payload, CliJsonContext.Default.ScanOutcome);
                if (outcome is not null)
                {
                    WriteOutcome(stdout, outcome);
                }
            }

            return 0;
        }

        if (InstanceLock.IsHeld(paths))
        {
            stderr.WriteLine("tkm: daemon is running but the control socket is unavailable.");
            return 1;
        }

        using var instanceLock = InstanceLock.TryAcquire(paths);
        if (instanceLock is null)
        {
            stderr.WriteLine("tkm: daemon is already running for this data directory.");
            return 1;
        }

        var settings = await SettingsFile.LoadAsync(paths, ct);
        var outcomeLocal = await ScanRunner.RunOnceAsync(paths, settings, ct);
        if (args.GetFlag("json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(outcomeLocal, CliJsonContext.Default.ScanOutcome));
        }
        else
        {
            WriteOutcome(stdout, outcomeLocal);
        }

        return 0;
    }

    internal static void WriteOutcome(TextWriter stdout, ScanOutcome outcome) =>
        stdout.WriteLine(
            $"scan complete in {outcome.Duration.TotalSeconds:F1}s: "
            + $"{outcome.DailySummaries} daily summaries, {outcome.UsageFactRows} usage rows, "
            + $"{outcome.SessionFactRows} session rows");
}
