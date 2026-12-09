namespace Tokenmetry.Cli.Daemon;

using Tokenmetry.Core.Models;
using Tokenmetry.Infrastructure.Configuration;

/// <summary>
/// 每轮热重载（设计 §6.2）：用不自愈的 <see cref="JsonAppSettingsStore.TryLoadAsync"/>；
/// 读不到/坏 JSON 时保留 last-good 并记一行日志，绝不悄悄把同步配置冲成默认值。
/// </summary>
public sealed class DaemonSettingsReloader(AppPaths paths, TextWriter log)
{
    private readonly JsonAppSettingsStore _store = new(paths);

    public async Task<AppSettings> ReloadAsync(AppSettings lastGood, CancellationToken ct)
    {
        var loaded = await _store.TryLoadAsync(ct);
        if (loaded is not null)
        {
            return loaded;
        }

        log.WriteLine("[daemon] settings.json unavailable or corrupt; keeping last known good configuration.");
        return lastGood;
    }
}
