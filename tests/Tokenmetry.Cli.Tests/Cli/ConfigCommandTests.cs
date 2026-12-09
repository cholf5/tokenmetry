namespace Tokenmetry.Cli.Tests.Cli;

using Tokenmetry.Cli.Commands;
using Tokenmetry.Infrastructure.Cache;
using Tokenmetry.Infrastructure.Configuration;

public sealed class ConfigCommandTests
{
    [Fact]
    public async Task Setup_PreservesUnrelatedSettingsAndResetsCursor()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"tokenmetry-cli-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var paths = new AppPaths(dir);
        var settingsStore = new JsonAppSettingsStore(paths);
        var initial = new Tokenmetry.Core.Models.AppSettings { Theme = "dark" };
        initial.ModelAliases["a"] = "b";
        await settingsStore.SaveAsync(initial);
        var db = new SqliteUsageStore(paths.CacheDbPath);
        await db.InitializeAsync();
        await db.SetSyncCursorAsync(DateTimeOffset.UtcNow, 42);

        var code = await SetupCommand.RunAsync(
            CliArguments.Parse(["setup", "--endpoint", "http://relay", "--token", "tok", "--name", "box"]),
            new CliEnvironment(dataDirOverride: dir),
            new StringWriter(),
            new StringWriter(),
            CancellationToken.None);

        Assert.Equal(0, code);
        var reloaded = await settingsStore.LoadAsync();
        Assert.Equal("dark", reloaded.Theme);
        Assert.Equal("b", reloaded.ModelAliases["a"]);
        Assert.True(reloaded.SyncEnabled);
        Assert.Equal("http://relay", reloaded.SyncEndpoint);
        Assert.Equal("tok", reloaded.SyncToken);
        Assert.Equal((null, 0L), await db.GetSyncCursorAsync());
        Assert.Equal("box", await db.GetLocalDeviceNameAsync());
    }

    [Fact]
    public async Task ConfigSet_EndpointResetsCursorAndMasksTokenInShow()
    {
        var (_, paths, stdout, _) = TestApp.Create();
        var settingsStore = new JsonAppSettingsStore(paths);
        await settingsStore.SaveAsync(new Tokenmetry.Core.Models.AppSettings
        {
            SyncEndpoint = "http://old",
            SyncToken = "abcdefghijklmnop",
        });
        var db = new SqliteUsageStore(paths.CacheDbPath);
        await db.InitializeAsync();
        await db.SetSyncCursorAsync(DateTimeOffset.UtcNow, 7);

        var setCode = await ConfigCommand.RunAsync(
            CliArguments.Parse(["config", "set", "sync.endpoint", "http://new"]),
            new CliEnvironment(dataDirOverride: paths.AppDataDirectory),
            new StringWriter(),
            new StringWriter(),
            CancellationToken.None);
        var showCode = await ConfigCommand.RunAsync(
            CliArguments.Parse(["config", "show"]),
            new CliEnvironment(dataDirOverride: paths.AppDataDirectory),
            stdout,
            new StringWriter(),
            CancellationToken.None);

        Assert.Equal(0, setCode);
        Assert.Equal(0, showCode);
        Assert.Equal((null, 0L), await db.GetSyncCursorAsync());
        Assert.Contains("abcd…mnop", stdout.ToString());
        Assert.DoesNotContain("abcdefghijklmnop", stdout.ToString());
    }

    [Theory]
    [InlineData("short", "***")]
    [InlineData("abcdefghijkl", "abcd…ijkl")]
    public void MaskToken_HidesMiddle(string token, string expected)
    {
        Assert.Equal(expected, ConfigCommand.MaskToken(token));
    }
}
