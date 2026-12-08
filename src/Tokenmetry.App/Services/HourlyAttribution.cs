using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Tokenmetry.App.Controls;
using Tokenmetry.App.Localization;
using Tokenmetry.Core.Models;

namespace Tokenmetry.App.Services;

/// <summary>
/// 小时分布的共用口径辅助（D-027 抽出）：时间分析页与总览页单日窗口共用 unknown 文案与入桶
/// 会话计数——口径同级不是"看起来差不多"，而是同一份实现。
/// <para>
/// 时间分析页的小时分布按会话 <c>first_seen_at</c> 的本地小时归桶（整个会话的 token/成本记到
/// 开始那个小时）；总览单日趋势改用<b>用量发生时间</b>归桶（<see cref="HourlyDistributionResult.Attribution"/>
/// = RecordTimestamp，曲线加总 + 残差 = KPI）。两种口径必须在各自页面标注（文案见
/// <c>Translations.AttributionSessionStart</c> / <c>AttributionRecordTimestamp</c>）。
/// </para>
/// </summary>
internal static class HourlyAttribution
{
    /// <summary>入桶会话数（= Σ 各桶 SessionCount；I-029 不变式：入桶 + unknown = 全部会话）。</summary>
    public static long SumKnownSessions(IReadOnlyList<HourlyUsageBucket> hours) =>
        hours.Sum(h => h.SessionCount);

    /// <summary>
    /// 按用量发生时间归因时的残差标注：「另有 M tokens 无分钟级时间戳，未计入小时分布」。
    /// 残差 = 窗口 facts 总量 − 小时桶加总（跨天会话已按当天小时计入，残差只覆盖真正无法归小时
    /// 的用量：CLI 日合计 / 日粒度来源 / 午夜锚定 / 未升级设备）；0 时返回 null（页面隐藏）。
    /// </summary>
    public static string? BuildUnattributedNote(long unattributedTokens)
    {
        if (unattributedTokens <= 0)
        {
            return null;
        }

        return string.Format(
            Translations.Instance.TrendUnattributedNoteFormat,
            TrendChart.FormatCompactTokens(unattributedTokens));
    }

    /// <summary>
    /// unknown 占比标注文案：
    /// 「N 个会话缺少精确时间，未计入小时分布（占 X.X%）」，unknown 会话携带 token 时追加
    /// 「，涉及 M tokens 用量」。占比分母 = 入桶 + unknown 会话数（每个会话非入桶即 unknown，
    /// 无第三态）；unknown 为 0 时返回 null（无需标注，页面隐藏）。
    /// </summary>
    public static string? BuildUnknownNote(long unknownSessions, long knownSessions, long unknownTokens)
    {
        if (unknownSessions <= 0)
        {
            return null;
        }

        var total = knownSessions + unknownSessions;
        var share = total > 0 ? (decimal)unknownSessions / total * 100m : 100m;
        var t = Translations.Instance;
        var note = string.Format(
            t.UnknownNoteFormat,
            unknownSessions.ToString("N0", CultureInfo.InvariantCulture),
            share.ToString("F1", CultureInfo.InvariantCulture));
        if (unknownTokens > 0)
        {
            note += string.Format(t.UnknownNoteTokensSuffix, TrendChart.FormatCompactTokens(unknownTokens));
        }

        return note;
    }
}
