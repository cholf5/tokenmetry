namespace Tokenmetry.Cli.Commands;

using Tokenmetry.Cli.Systemd;

/// <summary><c>tkm install</c> / <c>tkm uninstall</c>（设计 §7.1/§9.2）。</summary>
public static class InstallCommand
{
    public static async Task<int> RunAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        args.EnsureOnly("linger", "dry-run");
        var paths = env.ResolvePaths(args.Get("data-dir"));
        var nonDefaultDataDir =
            args.Has("data-dir")
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TOKENMETRY_DATA_DIR"));
        var executable = Environment.ProcessPath ?? "tkm";

        try
        {
            await SystemdInstaller.InstallAsync(
                executable,
                nonDefaultDataDir ? paths.AppDataDirectory : null,
                args.GetFlag("linger"),
                args.GetFlag("dry-run"),
                stdout,
                ct);
        }
        catch (Exception ex)
        {
            stderr.WriteLine($"tkm: {ex.Message}");
            return 1;
        }

        if (!args.GetFlag("dry-run"))
        {
            stdout.WriteLine($"Installed systemd user service: {SystemdInstaller.UnitPath()}");
            stdout.WriteLine("Check it with: systemctl --user status tokenmetry");
        }

        return 0;
    }

    public static async Task<int> RunUninstallAsync(
        CliArguments args, CliEnvironment env, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        args.EnsureOnly("dry-run");
        try
        {
            await SystemdInstaller.UninstallAsync(args.GetFlag("dry-run"), stdout, ct);
        }
        catch (Exception ex)
        {
            stderr.WriteLine($"tkm: {ex.Message}");
            return 1;
        }

        if (!args.GetFlag("dry-run"))
        {
            stdout.WriteLine("Removed systemd user service (data directory kept).");
        }

        return 0;
    }
}
