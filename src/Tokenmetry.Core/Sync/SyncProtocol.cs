using System.Globalization;

namespace Tokenmetry.Core.Sync;

/// <summary>
/// 同步协议能力线（I-056）：中继版本号与「是否支持整份快照」的判定。
/// 版本不是通用协商矩阵——只用这一条能力线回答「旧中继会不会静默吞掉 FullSnapshot」。
/// </summary>
public static class SyncProtocol
{
    /// <summary>
    /// 支持 <see cref="SyncPushRequest.FullSnapshot"/> 语义（先删该设备全部行、再摄取、data_epoch +1）
    /// 的中继最低版本。0.7.1 首次实现；0.7.0 及更早会把它当普通增量 upsert。
    /// 旧中继不上报版本（<c>ServerVersion</c> 为空）一律按不支持处理。
    /// </summary>
    public static readonly Version MinimumRelayVersionForFullSnapshot = new(0, 7, 1);

    /// <summary>
    /// 解析中继上报的三段版本号：容忍 <c>v</c> 前缀、缺段按 0、非数字后缀（如 <c>-beta</c>）忽略。
    /// 空值或首段不是数字 = 不可识别。
    /// </summary>
    public static bool TryParseVersion(string? value, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var segments = value.Trim().TrimStart('v', 'V').Split('.');
        var numbers = new int[3];
        for (var i = 0; i < numbers.Length; i++)
        {
            if (i >= segments.Length)
            {
                numbers[i] = 0;
                continue;
            }

            var segment = segments[i];
            var digits = 0;
            while (digits < segment.Length && digits < 9 && char.IsAsciiDigit(segment[digits]))
            {
                digits++;
            }

            // 首段必须可识别；后段乱码按 0（与更新检查的缺段口径一致）。
            if (digits == 0)
            {
                if (i == 0)
                {
                    return false;
                }

                numbers[i] = 0;
                continue;
            }

            numbers[i] = int.Parse(segment.AsSpan(0, digits), CultureInfo.InvariantCulture);
        }

        version = new Version(numbers[0], numbers[1], numbers[2]);
        return true;
    }

    /// <summary>中继版本是否达到「支持整份快照」的最低线；空/不可识别 = 不支持（安全默认）。</summary>
    public static bool SupportsFullSnapshot(string? relayVersion) =>
        TryParseVersion(relayVersion, out var version)
        && version.CompareTo(MinimumRelayVersionForFullSnapshot) >= 0;
}
