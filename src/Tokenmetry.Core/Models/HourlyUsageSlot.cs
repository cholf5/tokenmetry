namespace Tokenmetry.Core.Models;

/// <summary>
/// 一条 usage fact 行内的单小时用量（本地时区）。与 <see cref="SessionFact.FirstSeenAt"/> 的
/// "会话开始归因"不同，这是按<b>用量事件发生时间</b>归桶：采集层逐记录判定分钟级时间精度后，
/// 把同一 (day × agent × model × provider × host × project) 组合的精确记录按本地小时聚合，
/// 作为 <see cref="UsageFact.Hourly"/> 随行存储并跨端同步。
/// <para>
/// 不变式：<c>Σ Hourly.TotalTokens ≤ UsageFact.TotalTokens</c>——差值就是该行里没有分钟级
/// 时间戳、无法诚实归入任何小时的用量（日粒度来源 / UTC 或本地午夜锚定）。查询侧据此算出
/// 「未按小时归集」的残差，而不是把差值伪造进某个小时。
/// </para>
/// </summary>
public sealed class HourlyUsageSlot
{
    /// <summary>本地时区小时（0..23）。</summary>
    public int Hour { get; set; }

    public long InputTokens { get; set; }

    public long OutputTokens { get; set; }

    public long CacheReadTokens { get; set; }

    public long TotalTokens { get; set; }

    /// <summary>
    /// 该小时已知成本之和；没有任何已知成本时为 null（不是 0）。
    /// 未知成本纪律同 <see cref="AggregatedCost"/>：<see cref="HasUnknownCost"/> 为真时，
    /// 本值只是已知下限。
    /// </summary>
    public decimal? KnownCostUsd { get; set; }

    /// <summary>该小时内是否存在成本未知（缺价）的用量。</summary>
    public bool HasUnknownCost { get; set; }
}
