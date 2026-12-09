namespace Tokenmetry.Cli.Query;

using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;

/// <summary>
/// <c>--device</c> 解析（设计 §6.3）：null = 不给 filter——同步开启时看合并视图、关闭时强制本机；
/// <c>local</c> = 本机；其余先按 id、再按名字精确匹配；重名报候选，不静默取第一个。
/// </summary>
public static class DeviceResolver
{
    public static async Task<string?> ResolveAsync(
        string? option, AppSettings settings, IUsageStore store, CancellationToken ct)
    {
        var localId = await store.GetLocalDeviceIdAsync(ct);

        if (option is null)
        {
            return settings.SyncEnabled ? null : localId;
        }

        if (string.Equals(option, "local", StringComparison.Ordinal))
        {
            return localId;
        }

        var remotes = await store.GetRemoteDevicesAsync(ct);
        if (string.Equals(option, localId, StringComparison.Ordinal)
            || remotes.Any(device => string.Equals(device.DeviceId, option, StringComparison.Ordinal)))
        {
            return option;
        }

        var localName = await store.GetLocalDeviceNameAsync(ct);
        var matches = new List<(string Id, string Name)>();
        if (string.Equals(option, localName, StringComparison.Ordinal))
        {
            matches.Add((localId, localName));
        }

        matches.AddRange(remotes
            .Where(device => string.Equals(device.Name, option, StringComparison.Ordinal))
            .Select(device => (device.DeviceId, device.Name)));

        return matches.Count switch
        {
            1 => matches[0].Id,
            0 => throw new CliUsageException($"Unknown device '{option}'."),
            _ => throw new CliUsageException(
                $"Device name '{option}' is ambiguous: {string.Join(", ", matches.Select(match => match.Id))}"),
        };
    }
}
