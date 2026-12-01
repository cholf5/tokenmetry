using Tokenmetry.Core.Sync;

namespace Tokenmetry.Core.Abstractions;

/// <summary>
/// 同步后端抽象（relay 设计 A5）：官方中继、自建中继、社区实现（如 Cloudflare Worker）可插拔。
/// 实现负责 Bearer 认证与线协议编解码；编排（游标推进、设备对账、退避）在 SyncEngine。
/// </summary>
public interface ISyncBackend
{
    /// <summary>推送归属设备的行增量（服务端按 (device, PK) LWW 落库并发号 seq）。</summary>
    Task PushAsync(SyncPushRequest request, CancellationToken ct = default);

    /// <summary>
    /// 拉取账号内其他设备的行增量（seq 之后）与全设备清单。
    /// <b>整份快照能力</b>：响应必须带上 <see cref="SyncPullResponse.ServerVersion"/>（三段版本号，≥ 0.7.1）；
    /// 缺失按「不支持 <see cref="SyncPushRequest.FullSnapshot"/>」处理，引擎会跳过整份快照推送并保持推送
    /// 游标可重试（I-056）——社区实现不填该字段将永远无法推进首次全量快照。
    /// </summary>
    Task<SyncPullResponse> PullAsync(long sinceSeq, CancellationToken ct = default);

    Task<SyncDeviceListResponse> GetDevicesAsync(CancellationToken ct = default);

    Task RenameDeviceAsync(string deviceId, string name, CancellationToken ct = default);

    /// <summary>解绑设备（服务端清其行；其余设备经设备清单对账自然清除本地副本，A13）。</summary>
    Task RemoveDeviceAsync(string deviceId, CancellationToken ct = default);

    /// <summary>删除账号（服务端全清，A11；后续请求 401 即本地回未登录态）。</summary>
    Task DeleteAccountAsync(CancellationToken ct = default);

    /// <summary>读本账号排行榜偏好（displayName = 生效名：自定义 ?? 默认，leaderboard 设计 §4.3）。</summary>
    Task<LeaderboardPreferenceResponse> GetLeaderboardPreferenceAsync(CancellationToken ct = default);

    /// <summary>提交排行榜偏好（opt-in/off 即时生效；返回服务端回显的生效名供 UI 回填）。</summary>
    Task<LeaderboardPreferenceResponse> SetLeaderboardPreferenceAsync(LeaderboardPreferenceRequest request, CancellationToken ct = default);

    /// <summary>读账号设置键值（settings-sync 设计 §4.2；updatedAt = 服务端落库时间）。</summary>
    Task<IReadOnlyList<SyncedSetting>> GetSettingsAsync(CancellationToken ct = default);

    /// <summary>逐 key 写入账号设置（服务端赋 updatedAt 并 LWW；返回实际写入的行）。</summary>
    Task<IReadOnlyList<SyncedSetting>> PutSettingsAsync(IReadOnlyList<SyncedSettingUpdate> settings, CancellationToken ct = default);
}
