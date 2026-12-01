namespace Tokenmetry.Relay;

/// <summary>
/// 中继自身版本（I-056）：发版时由 <c>scripts/release.sh</c> 与客户端 csproj 同步提升，
/// 随 <c>/health</c> 与 <c>SyncPullResponse.ServerVersion</c> 上报。三段数字，客户端据此判断
/// 是否支持整份快照、以及设置页的「中转版本」告警。
/// </summary>
internal static class RelayVersion
{
    public static string Current { get; } = Format(typeof(RelayVersion).Assembly.GetName().Version);

    /// <summary>三段格式化；理论上 AssemblyVersion 只有两段（Build == -1）时退回两段，避免 ToString(3) 抛异常。</summary>
    private static string Format(Version? version) => version switch
    {
        null => "0.0.0",
        { Build: >= 0 } => version.ToString(3),
        _ => version.ToString(2),
    };
}
