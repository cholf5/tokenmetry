namespace Tokenmetry.Cli.Tests.Cli;

public sealed class CliArgumentsTests
{
    [Fact]
    public void Parse_SupportsEqualsAndSpaceForms()
    {
        var args = CliArguments.Parse(["setup", "--endpoint=http://x", "--token", "abc"]);

        Assert.Equal("setup", args.Command);
        Assert.Equal("http://x", args.Get("endpoint"));
        Assert.Equal("abc", args.Get("token"));
    }

    [Fact]
    public void Parse_TreatsTrailingOptionAsFlag()
    {
        var args = CliArguments.Parse(["status", "--json"]);

        Assert.True(args.GetFlag("json"));
    }

    [Fact]
    public void EnsureOnly_RejectsUnknownFlag()
    {
        var args = CliArguments.Parse(["status", "--bogus"]);

        Assert.Throws<CliUsageException>(() => args.EnsureOnly("--json"));
    }

    [Fact]
    public async Task Help_PrintsUsageAndReturnsZero()
    {
        var (app, _, stdout, _) = TestApp.Create();

        Assert.Equal(0, await app.RunAsync(["help"], CancellationToken.None));
        Assert.Contains("Usage", stdout.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VersionFlagWithoutCommand_PrintsVersion()
    {
        var (app, _, stdout, _) = TestApp.Create();

        Assert.Equal(0, await app.RunAsync(["--version"], CancellationToken.None));
        Assert.StartsWith("tkm ", stdout.ToString());
    }
}
