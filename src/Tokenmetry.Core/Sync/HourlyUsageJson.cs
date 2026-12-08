using System.Text.Json;
using Tokenmetry.Core.Models;

namespace Tokenmetry.Core.Sync;

/// <summary>
/// <see cref="UsageFact.Hourly"/> 的 JSON 编解码（本地 hourly_json 列与中继透传列共用）。
/// 走 <see cref="SyncJsonContext"/> 的 source-gen，AOT / 单文件发布下不走反射。
/// </summary>
public static class HourlyUsageJson
{
    /// <summary>序列化为 JSON 文本；null / 空列表返回 null（列存 NULL = 没有可归小时的用法）。</summary>
    public static string? Serialize(IReadOnlyList<HourlyUsageSlot>? slots)
    {
        if (slots is null || slots.Count == 0)
        {
            return null;
        }

        var list = slots as List<HourlyUsageSlot> ?? slots.ToList();
        return JsonSerializer.Serialize(list, SyncJsonContext.Default.ListHourlyUsageSlot);
    }

    /// <summary>反序列化；NULL / 空串 / 空数组都返回 null。单行损坏按「没有小时数据」处理
    /// （查询侧计入残差、页面可见），不让一条坏值拖垮整页查询或整轮同步。</summary>
    public static List<HourlyUsageSlot>? Deserialize(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }

        try
        {
            var list = JsonSerializer.Deserialize(json, SyncJsonContext.Default.ListHourlyUsageSlot);
            return list is { Count: > 0 } ? list : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
