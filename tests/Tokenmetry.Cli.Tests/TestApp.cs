namespace Tokenmetry.Cli.Tests;

using Tokenmetry.Infrastructure.Configuration;

/// <summary>命令层测试宿主：临时数据目录 + 可读的 stdout/stderr，绝不触碰真实用户目录。</summary>
internal static class TestApp
{
    public static (CliApplication App, AppPaths Paths, StringWriter Out, StringWriter Err) Create()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"tokenmetry-cli-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var paths = new AppPaths(dir);
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var app = new CliApplication(stdout, stderr, new CliEnvironment(dataDirOverride: dir));
        return (app, paths, stdout, stderr);
    }
}
