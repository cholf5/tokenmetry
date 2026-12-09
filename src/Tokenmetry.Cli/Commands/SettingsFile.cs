using Tokenmetry.Core.Models;
using Tokenmetry.Infrastructure.Configuration;

namespace Tokenmetry.Cli.Commands;

/// <summary>settings.json 读写的 CLI 口径：Unix 上写后收紧到 0600（token 明文落盘的既有取舍）。</summary>
internal static class SettingsFile
{
    public static async Task<AppSettings> LoadAsync(AppPaths paths, CancellationToken ct) =>
        await new JsonAppSettingsStore(paths).LoadAsync(ct);

    public static async Task SaveAsync(AppPaths paths, AppSettings settings, CancellationToken ct)
    {
        await new JsonAppSettingsStore(paths).SaveAsync(settings, ct);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(paths.SettingsFilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}
