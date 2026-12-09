using Tokenmetry.Infrastructure.Configuration;

namespace Tokenmetry.Cli;

/// <summary>
/// 进程环境（路径解析与时钟）：<c>--data-dir</c> &gt; 构造覆盖（测试） &gt; <c>TOKENMETRY_DATA_DIR</c>
/// &gt; 平台默认数据目录。查询与 daemon 共用同一份路径，确保 CLI 永远指向 daemon 正在写的库。
/// </summary>
public sealed class CliEnvironment
{
    private readonly string? _dataDirOverride;
    private readonly DateTimeOffset? _utcNow;

    public CliEnvironment(string? dataDirOverride = null, DateTimeOffset? utcNow = null)
    {
        _dataDirOverride = dataDirOverride;
        _utcNow = utcNow;
    }

    public DateTimeOffset UtcNow => _utcNow ?? DateTimeOffset.UtcNow;

    public AppPaths ResolvePaths(string? dataDirOption)
    {
        var directory = dataDirOption;
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = _dataDirOverride;
        }

        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = Environment.GetEnvironmentVariable("TOKENMETRY_DATA_DIR");
        }

        return string.IsNullOrWhiteSpace(directory)
            ? AppPaths.CreateDefault()
            : new AppPaths(Path.GetFullPath(directory));
    }
}
