namespace Tokenmetry.Cli.Tests.Systemd;

using Tokenmetry.Cli.Systemd;

public sealed class SystemdUnitTests
{
    [Fact]
    public void Build_IncludesExecStartAndOptionalDataDir()
    {
        var unit = SystemdUnitBuilder.Build("/usr/local/bin/tkm", "/srv/tokenmetry");

        Assert.Contains("ExecStart=/usr/local/bin/tkm daemon --foreground", unit);
        Assert.Contains("Environment=TOKENMETRY_DATA_DIR=/srv/tokenmetry", unit);
        Assert.Contains("Restart=on-failure", unit);
        Assert.Contains("WantedBy=default.target", unit);
    }

    [Fact]
    public void Build_QuotesExecutablePathWithSpaces()
    {
        var unit = SystemdUnitBuilder.Build("/opt/my tools/tkm", null);

        Assert.Contains("ExecStart=\"/opt/my tools/tkm\" daemon --foreground", unit);
        Assert.DoesNotContain("Environment=TOKENMETRY_DATA_DIR", unit);
    }

    [Fact]
    public void UnitPath_HonorsXdgConfigHome()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var previous = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        var temp = Path.Combine(Path.GetTempPath(), $"tokenmetry-cli-test-{Guid.NewGuid():N}");
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", temp);
        try
        {
            Assert.StartsWith(temp, SystemdInstaller.UnitPath());
            Assert.EndsWith("systemd/user/tokenmetry.service", SystemdInstaller.UnitPath());
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", previous);
        }
    }
}
