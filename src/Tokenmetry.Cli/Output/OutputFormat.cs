namespace Tokenmetry.Cli.Output;

using System.Globalization;
using Tokenmetry.Core.Models;

/// <summary>人读表格的数值格式：Invariant 数字、成本 4 位小数，未知成本显式 <c>n/a</c>。</summary>
public static class OutputFormat
{
    public static string Tokens(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    public static string Cost(AggregatedCost cost) =>
        cost.KnownCostUsd is { } known
            ? $"${known.ToString("0.0000", CultureInfo.InvariantCulture)}"
            : cost.HasUnknownCost ? "n/a" : "-";

    public static string Cost(decimal? known, bool unknown) =>
        known is { } value ? $"${value.ToString("0.0000", CultureInfo.InvariantCulture)}" : unknown ? "n/a" : "-";

    public static string Percent(decimal? share) =>
        share is { } value ? $"{(value * 100m).ToString("0.0", CultureInfo.InvariantCulture)}%" : "-";
}
