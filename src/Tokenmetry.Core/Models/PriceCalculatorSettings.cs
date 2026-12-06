namespace Tokenmetry.Core.Models;

/// <summary>
/// 计价器「总量 + 配比」的四个百分比权重（输入未命中 / 缓存读 / 缓存写 / 输出）。
/// 相对值：合计不必等于 100，计算时按占比归一（见 <c>ModelCostCalculator.SplitByRatio</c>）。
/// 只持久化配比偏好，不持久化瞬时 token 数（无复现价值，且扩大隐私面）。
/// </summary>
public sealed class PriceCalculatorRatioSetting
{
    public decimal FreshInputPercent { get; set; }

    public decimal CacheReadPercent { get; set; }

    public decimal CacheWritePercent { get; set; }

    public decimal OutputPercent { get; set; }
}

/// <summary>
/// 用户自定义的配比预设（内置三组不在设置里存，名称随语言走；只有用户保存的才落盘）。
/// </summary>
public sealed class PriceCalculatorRatioPresetSetting
{
    /// <summary>稳定 id（自定义预设以 <c>custom-</c> 前缀 + GUID）。</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>用户输入的预设名（原样保存，不做翻译）。</summary>
    public string Name { get; set; } = string.Empty;

    public decimal FreshInputPercent { get; set; }

    public decimal CacheReadPercent { get; set; }

    public decimal CacheWritePercent { get; set; }

    public decimal OutputPercent { get; set; }
}
