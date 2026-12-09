namespace Tokenmetry.Cli;

using Tokenmetry.Cli.Commands;

/// <summary>
/// 命令分发（设计 §7）：0 成功 / 1 运行错误 / 2 用法错误。各命令的选项集由命令自己
/// <see cref="CliArguments.EnsureOnly"/> 断言，全局选项始终允许。
/// </summary>
public sealed class CliApplication
{
    private readonly TextWriter _stdout;
    private readonly TextWriter _stderr;
    private readonly CliEnvironment _environment;

    public CliApplication(TextWriter stdout, TextWriter stderr, CliEnvironment environment)
    {
        _stdout = stdout;
        _stderr = stderr;
        _environment = environment;
    }

    public static string CurrentVersion =>
        typeof(CliApplication).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        CliArguments parsed;
        try
        {
            parsed = CliArguments.Parse(args);
        }
        catch (CliUsageException ex)
        {
            _stderr.WriteLine($"tkm: {ex.Message}");
            return 2;
        }

        if (parsed.GetFlag("help") || string.Equals(parsed.Command, "help", StringComparison.Ordinal))
        {
            _stdout.WriteLine(Usage);
            return 0;
        }

        if (string.Equals(parsed.Command, "version", StringComparison.Ordinal) || parsed.GetFlag("version"))
        {
            _stdout.WriteLine($"tkm {CurrentVersion}");
            return 0;
        }

        try
        {
            return parsed.Command switch
            {
                "setup" => await SetupCommand.RunAsync(parsed, _environment, _stdout, _stderr, ct),
                "daemon" => await DaemonCommand.RunAsync(parsed, _environment, _stdout, _stderr, ct),
                "config" => await ConfigCommand.RunAsync(parsed, _environment, _stdout, _stderr, ct),
                "summary" => await QueryCommands.RunSummaryAsync(parsed, _environment, _stdout, _stderr, ct),
                "scan" => await ScanCommand.RunAsync(parsed, _environment, _stdout, _stderr, ct),
                "sync" => await SyncCommand.RunAsync(parsed, _environment, _stdout, _stderr, ct),
                "status" => await StatusCommand.RunAsync(parsed, _environment, _stdout, _stderr, ct),
                "doctor" => await DoctorCommand.RunAsync(parsed, _environment, _stdout, _stderr, ct),
                "install" => await InstallCommand.RunAsync(parsed, _environment, _stdout, _stderr, ct),
                "uninstall" => await InstallCommand.RunUninstallAsync(parsed, _environment, _stdout, _stderr, ct),
                "daily" => await QueryCommands.RunDailyAsync(parsed, _environment, _stdout, _stderr, ct),
                "today" => await QueryCommands.RunTodayAsync(parsed, _environment, _stdout, _stderr, ct),
                "agents" => await QueryCommands.RunAgentsAsync(parsed, _environment, _stdout, _stderr, ct),
                "models" => await QueryCommands.RunModelsAsync(parsed, _environment, _stdout, _stderr, ct),
                "projects" => await QueryCommands.RunProjectsAsync(parsed, _environment, _stdout, _stderr, ct),
                "devices" => await QueryCommands.RunDevicesAsync(parsed, _environment, _stdout, _stderr, ct),
                "sessions" => await QueryCommands.RunSessionsAsync(parsed, _environment, _stdout, _stderr, ct),
                "hourly" => await QueryCommands.RunHourlyAsync(parsed, _environment, _stdout, _stderr, ct),
                _ => Unknown(parsed.Command),
            };
        }
        catch (CliUsageException ex)
        {
            _stderr.WriteLine($"tkm: {ex.Message}");
            return 2;
        }
        catch (OperationCanceledException)
        {
            _stderr.WriteLine("tkm: cancelled");
            return 1;
        }
        catch (Exception ex)
        {
            _stderr.WriteLine($"tkm: {ex.Message}");
            return 1;
        }
    }

    internal int Unknown(string command)
    {
        _stderr.WriteLine($"tkm: unknown command '{command}'. Run 'tkm help'.");
        return 2;
    }

    internal const string Usage = """
        Usage: tkm <command> [options]

        Daemon:
          daemon                 Collect usage and sync in the foreground
          status                 Show daemon and sync status
          scan                   Run one collection round
          sync                   Run one sync round
          setup                  Configure relay endpoint/token and device name
          config show|path|get|set
          doctor                 Check paths, database and relay reachability
          install | uninstall    Install/remove the systemd user service
          version

        Query:
          today                  Today's summary
          summary                KPI summary for a range
          daily                  Daily breakdown
          agents | models | projects | devices
          sessions               Session list
          hourly                 Hour-by-hour token distribution

        Common options:
          --data-dir <path>      Override the data directory
          --json                 Machine-readable output
        """;
}
