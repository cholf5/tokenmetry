using Tokenmetry.Core.Models;

namespace Tokenmetry.Core.Services;

/// <summary>
/// 模型计价器（独立工具，与统计无关）的一次估算结果：四桶 token 数（未命中输入 / 缓存读 /
/// 缓存写 / 输出）、分桶成本与总价。<see cref="TotalCostUsd"/> 与主管道同一公式
/// （<see cref="PricingEngine.ComputeCostBreakdown"/>，含长上下文分档），分桶值仅作展示。
/// </summary>
/// <param name="FreshInputTokens">未命中缓存的输入 tokens（按普通输入价计）。</param>
/// <param name="CacheReadTokens">命中缓存的输入 tokens（按缓存读价计）。</param>
/// <param name="CacheWriteTokens">写入缓存的 tokens（按缓存写价计）。</param>
/// <param name="OutputTokens">输出 tokens。</param>
/// <param name="FreshInputCostUsd">未命中输入的成本。</param>
/// <param name="CacheReadCostUsd">缓存命中的成本。</param>
/// <param name="CacheWriteCostUsd">缓存写入的成本。</param>
/// <param name="OutputCostUsd">输出的成本。</param>
/// <param name="TotalCostUsd">总成本（与主管道口径逐位一致）。</param>
/// <param name="BlendedPerMillionUsd">折合每百万 tokens 均价（总成本 / 总 tokens × 1M），便于跨模型比较。</param>
public sealed record ModelCostEstimate(
    long FreshInputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    long OutputTokens,
    decimal FreshInputCostUsd,
    decimal CacheReadCostUsd,
    decimal CacheWriteCostUsd,
    decimal OutputCostUsd,
    decimal TotalCostUsd,
    decimal BlendedPerMillionUsd)
{
    /// <summary>四桶合计（饱和加，防御极端输入；正常域内即普通加法）。</summary>
    public long TotalTokens => SaturatingAdd(
        SaturatingAdd(FreshInputTokens, CacheReadTokens),
        SaturatingAdd(CacheWriteTokens, OutputTokens));

    private static long SaturatingAdd(long left, long right)
    {
        var sum = unchecked(left + right);
        return sum < 0 ? long.MaxValue : sum;
    }
}

/// <summary>四桶 token 拆分结果（<see cref="ModelCostCalculator.SplitByRatio"/> 的出口）。</summary>
/// <param name="FreshInputTokens">未命中缓存的输入 tokens。</param>
/// <param name="CacheReadTokens">缓存读 tokens。</param>
/// <param name="CacheWriteTokens">缓存写 tokens。</param>
/// <param name="OutputTokens">输出 tokens。</param>
public readonly record struct TokenBucketSplit(
    long FreshInputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    long OutputTokens)
{
    /// <summary>四桶合计（等于拆分输入的总量）。</summary>
    public long TotalTokens => FreshInputTokens + CacheReadTokens + CacheWriteTokens + OutputTokens;
}

/// <summary>
/// 模型计价器（I-CALC 独立工具）：选模型 + 填用量 → 算费用。用量有两条入口——
/// ①「输入总量 × 缓存命中率」拆命中/未命中，缓存写独立一桶（<see cref="Calculate"/>）；
/// ②四桶 tokens 直接给（配比拆分后，<see cref="CalculateBuckets"/>）。两条入口最终都走
/// <see cref="CalculateBuckets"/>，计价公式零复制——一律经
/// <see cref="PricingEngine.ComputeCostBreakdown"/>，与统计/对账同源。
/// </summary>
public static class ModelCostCalculator
{
    /// <summary>
    /// 按命中率把输入总量拆成缓存命中 tokens：四舍五入（AwayFromZero，十进制乘法不引入
    /// 二进制表示误差），命中率钳到 [0,1]，结果不超输入总量。输入非正数返回 0。
    /// </summary>
    public static long SplitCacheRead(long inputTokens, decimal cacheHitRate)
    {
        if (inputTokens <= 0)
        {
            return 0;
        }

        var rate = Math.Clamp(cacheHitRate, 0m, 1m);
        var cacheRead = (long)Math.Round(inputTokens * rate, MidpointRounding.AwayFromZero);
        return Math.Clamp(cacheRead, 0, inputTokens);
    }

    /// <summary>
    /// 按「输入总量 + 命中率」计算一次估算（缓存写默认 0，保留旧入口语义）。
    /// token 数按非负钳制；<paramref name="model"/> 透传给计价公式（速度倍率按模型名解析）。
    /// </summary>
    public static ModelCostEstimate Calculate(
        ModelPriceEntry entry,
        long inputTokens,
        decimal cacheHitRate,
        long outputTokens,
        string? model = null)
    {
        return Calculate(entry, inputTokens, cacheHitRate, cacheWriteTokens: 0, outputTokens, model);
    }

    /// <summary>
    /// 按「输入总量 + 命中率 + 缓存写」计算一次估算：输入拆命中/未命中，缓存写独立成桶。
    /// </summary>
    public static ModelCostEstimate Calculate(
        ModelPriceEntry entry,
        long inputTokens,
        decimal cacheHitRate,
        long cacheWriteTokens,
        long outputTokens,
        string? model = null)
    {
        var cacheRead = SplitCacheRead(inputTokens, cacheHitRate);
        var freshInput = Math.Clamp(inputTokens - cacheRead, 0, long.MaxValue);
        return CalculateBuckets(entry, freshInput, cacheRead, cacheWriteTokens, outputTokens, model);
    }

    /// <summary>
    /// 四桶 tokens 直接计算（配比模式 / 精确分项都走这里）：各桶非负钳制后交给
    /// <see cref="PricingEngine.ComputeCostBreakdown"/>，分桶成本随速度倍率同步缩放。
    /// </summary>
    public static ModelCostEstimate CalculateBuckets(
        ModelPriceEntry entry,
        long freshInputTokens,
        long cacheReadTokens,
        long cacheWriteTokens,
        long outputTokens,
        string? model = null)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var freshInput = Math.Max(0, freshInputTokens);
        var cacheRead = Math.Max(0, cacheReadTokens);
        var cacheWrite = Math.Max(0, cacheWriteTokens);
        var output = Math.Max(0, outputTokens);

        var breakdown = PricingEngine.ComputeCostBreakdown(
            new TokenUsageDetail
            {
                InputTokens = freshInput,
                CacheReadTokens = cacheRead,
                CacheCreationTokens = cacheWrite,
                OutputTokens = output,
            },
            entry,
            model: model);

        // 饱和加：各桶非负，Sum 防御性取饱和式（与引擎同款防御）。
        var totalTokens = SaturatingAdd(
            SaturatingAdd(freshInput, cacheRead),
            SaturatingAdd(cacheWrite, output));
        var blended = totalTokens > 0 ? breakdown.TotalCostUsd * 1_000_000m / totalTokens : 0m;

        return new ModelCostEstimate(
            freshInput,
            cacheRead,
            cacheWrite,
            output,
            breakdown.InputCostUsd,
            breakdown.CacheReadCostUsd,
            breakdown.CacheWriteCostUsd,
            breakdown.OutputCostUsd,
            breakdown.TotalCostUsd,
            blended);
    }

    /// <summary>
    /// 把总量按四个权重拆成四桶（最大余数法：各桶之和 <b>恰等于</b> total）。
    /// 权重是相对值（UI 的百分比，合计不必等于 100——非 100 时按占比归一）；负权重按 0 处理，
    /// 权重合计 ≤0（或总量 ≤0）时四桶全 0。余数按小数部分从大到小分配，同分按桶序稳定。
    /// </summary>
    /// <param name="totalTokens">要拆分的总 tokens（负值按 0）。</param>
    /// <param name="freshInputWeight">未命中输入的权重（如 20 表示 20%）。</param>
    /// <param name="cacheReadWeight">缓存读的权重。</param>
    /// <param name="cacheWriteWeight">缓存写的权重。</param>
    /// <param name="outputWeight">输出的权重。</param>
    public static TokenBucketSplit SplitByRatio(
        long totalTokens,
        decimal freshInputWeight,
        decimal cacheReadWeight,
        decimal cacheWriteWeight,
        decimal outputWeight)
    {
        var total = Math.Max(0, totalTokens);
        var weights = new[]
        {
            Math.Max(0m, freshInputWeight),
            Math.Max(0m, cacheReadWeight),
            Math.Max(0m, cacheWriteWeight),
            Math.Max(0m, outputWeight),
        };

        var weightSum = weights[0] + weights[1] + weights[2] + weights[3];
        if (total == 0 || weightSum <= 0m)
        {
            return default;
        }

        // 先归一成占比再乘总量：避免「总量 × 大权重」在 decimal 域溢出；占比之和恰为 1（±末位）。
        var exact = new decimal[4];
        var floors = new long[4];
        var assigned = 0L;
        for (var i = 0; i < 4; i++)
        {
            exact[i] = total * (weights[i] / weightSum);
            floors[i] = (long)decimal.Floor(exact[i]);
            assigned += floors[i];
        }

        var remainder = total - assigned;
        // 最多 3 个余数（4 个 floor 各损失 <1）；按小数部分降序、桶序升序补 1。
        var order = new[] { 0, 1, 2, 3 };
        var fractions = new decimal[4];
        for (var i = 0; i < 4; i++)
        {
            fractions[i] = exact[i] - floors[i];
        }

        for (var i = 0; i < 3; i++)
        {
            for (var j = i + 1; j < 4; j++)
            {
                if (fractions[order[j]] > fractions[order[i]])
                {
                    (order[i], order[j]) = (order[j], order[i]);
                }
            }
        }

        for (var k = 0L; k < remainder; k++)
        {
            floors[order[(int)(k % 4)]]++;
        }

        return new TokenBucketSplit(floors[0], floors[1], floors[2], floors[3]);
    }

    private static long SaturatingAdd(long left, long right)
    {
        var sum = unchecked(left + right);
        return sum < 0 ? long.MaxValue : sum;
    }
}
