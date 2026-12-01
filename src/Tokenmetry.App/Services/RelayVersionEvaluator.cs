using System;
using Tokenmetry.Core.Sync;

namespace Tokenmetry.App.Services;

/// <summary>
/// 中继版本相对客户端的状态（I-056）：设置页据此决定显示「中转版本」与哪种告警。
/// </summary>
public enum RelayVersionState
{
    /// <summary>中继未上报版本（旧中继 / 连不上）——按不支持整份快照处理，给出升级提示。</summary>
    Unknown,

    /// <summary>中继版本低于客户端：可能缺少修复，提示升级中继（附复制命令与文档）。</summary>
    Outdated,

    /// <summary>中继版本等于客户端：正常。</summary>
    Current,

    /// <summary>中继版本高于客户端：引导更新应用，不降级中继。</summary>
    Newer,
}

/// <summary>中继版本状态判定（纯函数，便于单测）。</summary>
public static class RelayVersionEvaluator
{
    public static RelayVersionState Evaluate(string? relayVersion, Version clientVersion)
    {
        if (!SyncProtocol.TryParseVersion(relayVersion, out var relay))
        {
            return RelayVersionState.Unknown;
        }

        var comparison = relay.CompareTo(clientVersion);
        return comparison < 0
            ? RelayVersionState.Outdated
            : comparison > 0
                ? RelayVersionState.Newer
                : RelayVersionState.Current;
    }
}
