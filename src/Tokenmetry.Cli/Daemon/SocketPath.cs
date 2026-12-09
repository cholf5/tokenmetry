namespace Tokenmetry.Cli.Daemon;

using System.Security.Cryptography;
using System.Text;
using Tokenmetry.Infrastructure.Configuration;

/// <summary>
/// 控制通道地址（设计 §8）：数据目录内的 <c>tokenmetry.sock</c>；若路径超过 Unix domain socket
/// 的平台上限（Linux/macOS 约 104 字节，临时目录可能很长），退到短路径 <c>/tmp</c>，文件名带数据目录哈希，
/// 保证同一 profile 的客户端与服务端解析到同一地址。
/// </summary>
public static class SocketPath
{
    private const int MaxUnixPathBytes = 100;

    public static string Resolve(AppPaths paths)
    {
        var preferred = Path.Combine(paths.AppDataDirectory, "tokenmetry.sock");
        if (Encoding.UTF8.GetByteCount(preferred) <= MaxUnixPathBytes)
        {
            return preferred;
        }

        var hash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(paths.AppDataDirectory)))[..12].ToLowerInvariant();
        var tempRoot = OperatingSystem.IsWindows() ? Path.GetTempPath() : "/tmp";
        var fallback = Path.Combine(tempRoot, $"tokenmetry-{hash}.sock");
        return Encoding.UTF8.GetByteCount(fallback) <= MaxUnixPathBytes
            ? fallback
            : throw new IOException(
                $"No short-enough path for the control socket (data directory: {paths.AppDataDirectory}).");
    }
}
