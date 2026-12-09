namespace Tokenmetry.Cli.Daemon;

using Tokenmetry.Infrastructure.Configuration;

/// <summary>
/// 单实例锁（设计 §5.4）：数据目录 <c>daemon.lock</c> 独占持有；同一目录只允许一个采集者。
/// Unix 上 FileShare.None 由 .NET 映射为 flock 语义。
/// </summary>
public sealed class InstanceLock : IDisposable
{
    private const string FileName = "daemon.lock";
    private readonly FileStream _stream;

    private InstanceLock(FileStream stream) => _stream = stream;

    public static InstanceLock? TryAcquire(AppPaths paths)
    {
        Directory.CreateDirectory(paths.AppDataDirectory);
        try
        {
            var stream = new FileStream(
                Path.Combine(paths.AppDataDirectory, FileName),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
            return new InstanceLock(stream);
        }
        catch (IOException)
        {
            return null;
        }
    }

    public static bool IsHeld(AppPaths paths)
    {
        // 数据目录不存在 = 从未运行过，绝不能被 DirectoryNotFoundException（IOException 子类）
        // 误判成"锁被占"——首台服务器的第一条 tkm scan/status 会因此直接失败。
        if (!Directory.Exists(paths.AppDataDirectory))
        {
            return false;
        }

        try
        {
            using var stream = new FileStream(
                Path.Combine(paths.AppDataDirectory, FileName),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    public void Dispose() => _stream.Dispose();
}
