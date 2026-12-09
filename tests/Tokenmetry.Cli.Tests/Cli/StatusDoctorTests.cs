namespace Tokenmetry.Cli.Tests.Cli;

using Tokenmetry.Infrastructure.Cache;

public sealed class StatusDoctorTests
{
    [Fact]
    public async Task Status_WithoutDaemon_ReportsNotRunning()
    {
        var (app, paths, stdout, _) = TestApp.Create();
        var store = new SqliteUsageStore(paths.CacheDbPath);
        await store.InitializeAsync();

        var code = await app.RunAsync(["status"], CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Contains("not running", stdout.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Status_WithoutDatabase_ReturnsZeroWithGuidance()
    {
        var (app, _, stdout, _) = TestApp.Create();

        Assert.Equal(0, await app.RunAsync(["status"], CancellationToken.None));
        Assert.Contains("tkm scan", stdout.ToString());
    }

    [Fact]
    public async Task Status_WithMissingDataDirectory_ReportsNotRunning()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"tokenmetry-missing-{Guid.NewGuid():N}");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var app = new CliApplication(stdout, stderr, new CliEnvironment(dataDirOverride: dir));

        var code = await app.RunAsync(["status"], CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Contains("not running", stdout.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Status_JsonWithoutDaemon_IsParseable()
    {
        var (app, paths, stdout, _) = TestApp.Create();

        Assert.Equal(0, await app.RunAsync(["status", "--json"], CancellationToken.None));

        var json = stdout.ToString();
        Assert.StartsWith("{", json.TrimStart());
        Assert.Contains("\"status\": \"not running\"", json);
        Assert.Contains(paths.AppDataDirectory, json);
    }

    [Fact]
    public async Task Doctor_Json_IsParseable()
    {
        var (app, paths, stdout, _) = TestApp.Create();

        Assert.Equal(0, await app.RunAsync(["doctor", "--json"], CancellationToken.None));

        var json = stdout.ToString();
        Assert.StartsWith("{", json.TrimStart());
        Assert.Contains("\"dataDirectory\"", json);
        Assert.Contains(paths.SettingsFilePath, json);
    }

    [Fact]
    public async Task Doctor_PrintsPathsAndConfigState()
    {
        var (app, paths, stdout, _) = TestApp.Create();

        Assert.Equal(0, await app.RunAsync(["doctor"], CancellationToken.None));

        var text = stdout.ToString();
        Assert.Contains(paths.AppDataDirectory, text);
        Assert.Contains(paths.SettingsFilePath, text);
        Assert.Contains("sync", text, StringComparison.OrdinalIgnoreCase);
    }
}
