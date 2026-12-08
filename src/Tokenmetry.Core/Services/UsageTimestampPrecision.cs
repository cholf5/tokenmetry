namespace Tokenmetry.Core.Services;

/// <summary>
/// 用量事件时间戳的分钟级精度判定（I-029 小时分布 / D-027 单日趋势共用；采集侧与查询侧同一条规则）。
/// 两条"日锚定"形态都判为"无分钟级精度"，宁排除不伪造：
/// <list type="bullet">
/// <item>UTC 午夜锚定（<c>ToUnixTimeMilliseconds()</c> 恰为一天毫秒数的整数倍，含纪元 0）——日期级
/// 来源（Goose 解析 "{date}T00:00:00Z"）与各 loader 的纪元兜底都锚定 UTC 午夜。该判定与查询时区
/// 无关：非 UTC 机器上只查本地 TimeOfDay 会把 UTC 午夜锚定误判成"有精度"并伪造进本地小时桶。</item>
/// <item>查询时区下 00:00:00.000（本地日锚定）——本地午夜锚定的来源同样无法证明携带分钟级精度。</item>
/// </list>
/// 代价：真实发生在 UTC / 本地午夜的用量被保守排除并计入"未按小时归集"残差（可见而非丢失）。
/// </summary>
public static class UsageTimestampPrecision
{
    private const long MillisecondsPerDay = 86_400_000;

    public static bool IsMinuteLevel(DateTimeOffset timestamp, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        if (timestamp.ToUnixTimeMilliseconds() % MillisecondsPerDay == 0)
        {
            return false;
        }

        return TimeZoneInfo.ConvertTime(timestamp, timeZone).TimeOfDay != TimeSpan.Zero;
    }
}
