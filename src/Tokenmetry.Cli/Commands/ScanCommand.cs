using System.Text.Json;
using Tokenmetry.Cli.Daemon;
using Tokenmetry.Cli.Output;

namespace Tokenmetry.Cli.Commands;

public static class ScanCommand
{
    public static async Task<int> RunAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        args.EnsureOnly();
        var paths = env.ResolvePaths(args.Get("data-dir"));
        var settings = await SettingsFile.LoadAsync(paths, ct);
        var outcome = await ScanRunner.RunAsync(paths, settings, ct);

        if (args.GetFlag("json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(outcome, CliJsonContext.Default.ScanOutcome));
            return 0;
        }

        stdout.WriteLine(
            $"scan complete in {outcome.Duration.TotalSeconds:F1}s: "
            + $"{outcome.DailySummaries} daily summaries, {outcome.UsageFactRows} usage rows, "
            + $"{outcome.SessionFactRows} session rows");
        return 0;
    }
}
