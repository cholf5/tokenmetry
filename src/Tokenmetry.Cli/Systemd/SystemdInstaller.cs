namespace Tokenmetry.Cli.Systemd;

using System.Diagnostics;

/// <summary>systemd 用户服务安装/卸载（设计 §9.2）：必须作为目标用户的 user unit 运行。</summary>
public static class SystemdInstaller
{
    private const string ServiceName = "tokenmetry";

    public static string UnitPath()
    {
        var configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrWhiteSpace(configHome))
        {
            configHome = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        }

        return Path.Combine(configHome, "systemd", "user", $"{ServiceName}.service");
    }

    public static async Task InstallAsync(
        string executablePath,
        string? dataDir,
        bool linger,
        bool dryRun,
        TextWriter stdout,
        CancellationToken ct)
    {
        var unit = SystemdUnitBuilder.Build(executablePath, dataDir);
        if (dryRun)
        {
            stdout.WriteLine(unit);
            return;
        }

        EnsureLinux();
        var path = UnitPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, unit, ct);
        await RunAsync("systemctl", ["--user", "daemon-reload"], ct);
        await RunAsync("systemctl", ["--user", "enable", "--now", ServiceName], ct);

        if (linger)
        {
            await RunAsync("loginctl", ["enable-linger", Environment.UserName], ct);
        }
    }

    public static async Task UninstallAsync(bool dryRun, TextWriter stdout, CancellationToken ct)
    {
        if (dryRun)
        {
            stdout.WriteLine($"systemctl --user disable --now {ServiceName}");
            stdout.WriteLine($"rm {UnitPath()}");
            return;
        }

        EnsureLinux();
        await RunAsync("systemctl", ["--user", "disable", "--now", ServiceName], ct);
        File.Delete(UnitPath());
        await RunAsync("systemctl", ["--user", "daemon-reload"], ct);
    }

    private static void EnsureLinux()
    {
        if (!OperatingSystem.IsLinux())
        {
            throw new InvalidOperationException("systemd user service install is only supported on Linux.");
        }
    }

    private static async Task RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start '{fileName}'.");
        var stderr = await process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"{fileName} {string.Join(' ', arguments)} failed (exit {process.ExitCode}): {stderr.Trim()}");
        }
    }
}
