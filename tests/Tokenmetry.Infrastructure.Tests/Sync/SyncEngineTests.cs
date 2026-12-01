namespace Tokenmetry.Infrastructure.Tests.Sync;

using Microsoft.Data.Sqlite;
using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Sync;
using Tokenmetry.Infrastructure.Cache;
using Tokenmetry.Infrastructure.Sync;

/// <summary>
/// 同步引擎（relay 计划 Task 9 / 设计 A13、G3）：pull 循环（hasMore 续拉，拿到中继版本）→
/// 增量 push（游标之后本机行；整份快照需版本确认）→ 远端落地 → 设备清单对账清退 → 游标推进；
/// 未开启时零出站。
/// </summary>
public sealed class SyncEngineTests : IAsyncLifetime
{
    private string _tempDbPath = null!;
    private SqliteUsageStore _store = null!;
    private string? _localDeviceId;

    public async Task InitializeAsync()
    {
        _tempDbPath = Path.Combine(Path.GetTempPath(), $"tokenmetry-sync-{Guid.NewGuid():N}.db");
        _store = new SqliteUsageStore(_tempDbPath);
        await _store.InitializeAsync();
        _localDeviceId = await _store.GetLocalDeviceIdAsync();
    }

    public async Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        if (!File.Exists(_tempDbPath))
        {
            return;
        }

        for (var i = 0; i < 5; i++)
        {
            try
            {
                File.Delete(_tempDbPath);
                break;
            }
            catch (IOException)
            {
                await Task.Delay(100);
            }
        }
    }

    /// <summary>捕获 push/pull 调用的 fake 后端（编排断言的观察点）。</summary>
    private sealed class FakeBackend : ISyncBackend
    {
        public int PushCount;

        public SyncPushRequest? LastPush;

        public List<long> PullSequences { get; } = new();

        public Func<long, SyncPullResponse> PullResponder { get; set; } =
            since => new SyncPullResponse(
                0, new List<UsageFact>(), new List<SessionFact>(), new List<SyncDeviceInfo>(), false, "0.7.1");

        public int DeviceListQueries;

        public Task PushAsync(SyncPushRequest request, CancellationToken ct = default)
        {
            PushCount++;
            LastPush = request;
            return Task.CompletedTask;
        }

        public async Task<SyncPullResponse> PullAsync(long sinceSeq, CancellationToken ct = default)
        {
            PullSequences.Add(sinceSeq);
            return PullResponder(sinceSeq);
        }

        public Task<SyncDeviceListResponse> GetDevicesAsync(CancellationToken ct = default)
        {
            DeviceListQueries++;
            return Task.FromResult(new SyncDeviceListResponse(new List<SyncDeviceInfo>()));
        }

        public Task RenameDeviceAsync(string deviceId, string name, CancellationToken ct = default) => Task.CompletedTask;

        public Task RemoveDeviceAsync(string deviceId, CancellationToken ct = default) => Task.CompletedTask;

        public Task DeleteAccountAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<LeaderboardPreferenceResponse> GetLeaderboardPreferenceAsync(CancellationToken ct = default) =>
            Task.FromResult(new LeaderboardPreferenceResponse(false, null));

        public Task<LeaderboardPreferenceResponse> SetLeaderboardPreferenceAsync(LeaderboardPreferenceRequest request, CancellationToken ct = default) =>
            Task.FromResult(new LeaderboardPreferenceResponse(request.OptIn, request.DisplayName));

        public Task<IReadOnlyList<SyncedSetting>> GetSettingsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SyncedSetting>>(Array.Empty<SyncedSetting>());

        public Task<IReadOnlyList<SyncedSetting>> PutSettingsAsync(IReadOnlyList<SyncedSettingUpdate> settings, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SyncedSetting>>(Array.Empty<SyncedSetting>());
    }

    private static SyncDeviceInfo Device(string id, string name = "Device", int dataEpoch = 0) =>
        new(id, name, new DateTimeOffset(2026, 6, 19, 12, 0, 0, TimeSpan.Zero), dataEpoch);

    [Fact]
    public async Task RunOnce_first_run_pushes_a_full_snapshot_even_when_empty()
    {
        var backend = new FakeBackend();
        var engine = new SyncEngine(_store, () => backend);

        await engine.RunOnceAsync();

        backend.LastPush.Should().NotBeNull("游标为 null = 首轮 / 迁移复位，必须推快照");
        backend.LastPush!.FullSnapshot.Should().BeTrue();

        // 空快照也要推进推送游标：否则每轮都会重复推快照、反复推进服务端 epoch。
        await engine.RunOnceAsync();
        backend.PushCount.Should().Be(1);
    }

    [Fact]
    public async Task RunOnce_FullSnapshot_OldRelay_DoesNotPush_AndKeepsPushCursor()
    {
        // I-056：旧中继不返回版本 = 不认识 FullSnapshot。推出去会被当普通增量静默吞掉，
        // 旧行永久留存；所以本轮不推、推送游标保持 null，只拉不推，等升级后自动补推。
        await _store.UpsertUsageFactsAsync(new List<UsageFact>
        {
            new() { Day = "2026-06-19", Grain = UsageFactGrain.Full, TotalTokens = 10 },
        });
        var backend = new FakeBackend
        {
            PullResponder = _ => new SyncPullResponse(
                4, new List<UsageFact>(), new List<SessionFact>(), new List<SyncDeviceInfo>(), false),
        };
        var engine = new SyncEngine(_store, () => backend);

        var result = await engine.RunOnceAsync();

        result.Should().NotBeNull();
        result!.SnapshotRejected.Should().BeTrue();
        result.ServerVersion.Should().BeNull();
        backend.PushCount.Should().Be(0, "版本未知/过旧时不得把整份快照推给旧中继");
        var cursor = await _store.GetSyncCursorAsync();
        cursor.LastPushedAt.Should().BeNull("游标不推进，下一轮仍会重试整份快照");
        cursor.LastPullSeq.Should().Be(4, "暂停的只是推送，拉取照常推进");
    }

    [Fact]
    public async Task RunOnce_FullSnapshot_AfterRelayUpgrade_PushesAndAdvances()
    {
        // 回归锁定：旧中继期跳过快照后，用户升级中继 → 下一轮 pull 看到新版本 → 自动补推整份快照，
        // 无需关开同步或手工复位游标。
        await _store.UpsertUsageFactsAsync(new List<UsageFact>
        {
            new() { Day = "2026-06-19", Grain = UsageFactGrain.Full, TotalTokens = 10 },
        });
        var backend = new FakeBackend
        {
            PullResponder = _ => new SyncPullResponse(
                4, new List<UsageFact>(), new List<SessionFact>(), new List<SyncDeviceInfo>(), false),
        };
        var engine = new SyncEngine(_store, () => backend);

        var rejected = await engine.RunOnceAsync();
        rejected!.SnapshotRejected.Should().BeTrue();
        backend.PushCount.Should().Be(0);

        backend.PullResponder = _ => new SyncPullResponse(
            5, new List<UsageFact>(), new List<SessionFact>(), new List<SyncDeviceInfo>(), false, "0.7.1");
        var accepted = await engine.RunOnceAsync();

        accepted!.SnapshotRejected.Should().BeFalse();
        accepted.ServerVersion.Should().Be("0.7.1");
        backend.LastPush.Should().NotBeNull("升级后补推整份快照");
        backend.LastPush!.FullSnapshot.Should().BeTrue();
        (await _store.GetSyncCursorAsync()).LastPushedAt.Should().NotBeNull("接受后推进推送游标");
    }

    [Fact]
    public async Task RunOnce_purges_remote_device_copies_when_its_epoch_changes()
    {
        var backend = new FakeBackend();
        var engine = new SyncEngine(_store, () => backend);
        var t1 = new DateTimeOffset(2026, 6, 19, 10, 0, 0, TimeSpan.Zero);
        var t2 = new DateTimeOffset(2026, 6, 19, 11, 0, 0, TimeSpan.Zero);

        backend.PullResponder = _ => new SyncPullResponse(
            1, [], [], [Device("remote-1", dataEpoch: 0)], false, "0.7.1");
        await engine.RunOnceAsync();

        await _store.UpsertRemoteUsageFactsAsync(
        [
            new UsageFact
            {
                Device = "remote-1", Day = "2026-06-19", Grain = UsageFactGrain.Full,
                Agent = "Claude Code", Project = "p", Host = string.Empty,
                TotalTokens = 111, UpdatedAt = t1,
            },
        ]);

        backend.PullResponder = _ => new SyncPullResponse(
            2,
            [
                new UsageFact
                {
                    Device = "remote-1", Day = "2026-06-19", Grain = UsageFactGrain.Full,
                    Agent = "Claude Code", Project = "p", Host = "Cindy",
                    TotalTokens = 222, UpdatedAt = t2,
                },
            ],
            [],
            [Device("remote-1", dataEpoch: 1)],
            false,
            "0.7.1");

        var result = await engine.RunOnceAsync();

        result!.PurgedDeviceIds.Should().Contain("remote-1");
        var remoteFacts = (await _store.GetUsageFactsAsync()).Where(fact => fact.Device == "remote-1").ToList();
        remoteFacts.Should().ContainSingle("epoch 变化先把该设备旧副本清掉，再应用新快照")
            .Which.Host.Should().Be("Cindy");
        remoteFacts.Single().TotalTokens.Should().Be(222);
    }

    [Fact]
    public async Task RunOnce_PushesLocalSinceCursor_PullsRemote_LandsRows()
    {
        await _store.UpsertUsageFactsAsync(new List<UsageFact>
        {
            new() { Day = "2026-06-19", Grain = UsageFactGrain.Full, TotalTokens = 10 },
            new() { Day = "2026-06-20", Grain = UsageFactGrain.Full, TotalTokens = 20 },
        });
        var deviceId = await _store.GetLocalDeviceIdAsync();

        var remoteAt = new DateTimeOffset(2026, 6, 19, 11, 0, 0, TimeSpan.Zero);
        var backend = new FakeBackend
        {
            PullResponder = _ => new SyncPullResponse(
                Seq: 7,
                UsageFacts: new List<UsageFact>
                {
                    new() { Device = "devB", Day = "2026-06-21", Grain = UsageFactGrain.Full, TotalTokens = 30, CostUsd = 0.3m, UpdatedAt = remoteAt },
                },
                SessionFacts: new List<SessionFact>
                {
                    new() { Device = "devB", SessionId = "s-b", TotalTokens = 30, FirstSeenAt = remoteAt, LastSeenAt = remoteAt, UpdatedAt = remoteAt },
                },
                Devices: new List<SyncDeviceInfo> { Device("devB", "Laptop") },
                HasMore: false,
                ServerVersion: "0.7.1"),
        };
        var engine = new SyncEngine(_store, () => backend);

        var result = await engine.RunOnceAsync();

        result.Should().NotBeNull();
        result!.PushedUsage.Should().Be(2);
        result.PushedSessions.Should().Be(0);
        result.PulledUsage.Should().Be(1);
        result.PulledSessions.Should().Be(1);
        backend.LastPush.Should().NotBeNull();
        backend.LastPush!.UsageFacts.Should().HaveCount(2, "push 只含本机行");
        backend.LastPush.UsageFacts.Select(row => row.Device).Should().OnlyContain(device => device == deviceId);

        var facts = await _store.GetUsageFactsAsync();
        facts.Should().Contain(row => row.Device == "devB" && row.TotalTokens == 30, "远端行落地");
        facts.Should().Contain(row => row.Device == deviceId);
        var sessions = await _store.GetSessionFactsAsync();
        sessions.Should().ContainSingle(row => row.SessionId == "s-b");
        (await _store.GetRemoteDevicesAsync()).Should().ContainSingle(device => device.DeviceId == "devB" && device.Name == "Laptop");
    }

    [Fact]
    public async Task RunOnce_PurgesDevicesMissingFromList()
    {
        var at = new DateTimeOffset(2026, 6, 19, 11, 0, 0, TimeSpan.Zero);
        await _store.UpsertRemoteUsageFactsAsync(new List<UsageFact>
        {
            new() { Device = "X", Day = "2026-06-19", Grain = UsageFactGrain.Full, TotalTokens = 7, UpdatedAt = at },
        });
        await _store.UpsertRemoteDevicesAsync(new List<SyncDeviceInfo> { Device("X", "Ghost") });

        var backend = new FakeBackend
        {
            PullResponder = _ => new SyncPullResponse(
                Seq: 9, new List<UsageFact>(), new List<SessionFact>(),
                new List<SyncDeviceInfo> { Device("devB") }, false, "0.7.1"),
        };
        var engine = new SyncEngine(_store, () => backend);

        var result = await engine.RunOnceAsync();

        result!.PurgedDeviceIds.Should().Equal(new[] { "X" }, "A13：清单里消失的已知设备被对账清退");
        (await _store.GetUsageFactsAsync()).Should().NotContain(row => row.Device == "X");
        (await _store.GetRemoteDevicesAsync()).Select(device => device.DeviceId).Should().NotContain("X");
        (await _store.GetRemoteDevicesAsync()).Select(device => device.DeviceId).Should().Contain("devB");
    }

    [Fact]
    public async Task RunOnce_AdvancesCursors()
    {
        await _store.UpsertUsageFactsAsync(new List<UsageFact>
        {
            new() { Day = "2026-06-19", Grain = UsageFactGrain.Full, TotalTokens = 10 },
        });
        var localUpdatedAt = (await _store.GetLocalUsageFactsSinceAsync(DateTimeOffset.MinValue))[0].UpdatedAt!.Value;

        var remoteAt = new DateTimeOffset(2026, 6, 19, 11, 0, 0, TimeSpan.Zero);
        var page = 0;
        var backend = new FakeBackend
        {
            PullResponder = _ =>
            {
                page++;
                return page == 1
                    ? new SyncPullResponse(10, new List<UsageFact>(), new List<SessionFact>(), new List<SyncDeviceInfo> { Device("devB") }, HasMore: true, ServerVersion: "0.7.1")
                    : new SyncPullResponse(
                        42,
                        new List<UsageFact> { new() { Device = "devB", Day = "2026-06-22", Grain = UsageFactGrain.Full, TotalTokens = 5, UpdatedAt = remoteAt } },
                        new List<SessionFact>(),
                        new List<SyncDeviceInfo> { Device("devB") },
                        HasMore: false,
                        ServerVersion: "0.7.1");
            },
        };
        var engine = new SyncEngine(_store, () => backend);

        await engine.RunOnceAsync();

        backend.PullSequences.Should().ContainInOrder(new long[] { 0, 10 }, "hasMore 续拉以上一响应 Seq 为游标");
        backend.PullSequences.Should().HaveCount(2);
        var cursor = await _store.GetSyncCursorAsync();
        cursor.LastPushedAt.Should().Be(localUpdatedAt, "推送游标 = 批次内最大 updated_at");
        cursor.LastPullSeq.Should().Be(42, "拉取游标 = 末次响应 Seq");
    }

    [Fact]
    public async Task RunOnce_RemoteDevices_ExcludesCaller()
    {
        // 终审 C2/I3：pull 响应的设备清单包含 caller 自身（服务端如此返回），
        // 落本地 remote_devices 时必须剔除——本机不是"远端设备"，进清单会让 UI 重复出本机、
        // 且让对账清退把本机当作可清退对象。
        var backend = new FakeBackend
        {
            PullResponder = _ => new SyncPullResponse(
                Seq: 3, new List<UsageFact>(), new List<SessionFact>(),
                new List<SyncDeviceInfo> { Device(_localDeviceId!, "Self"), Device("devB", "Laptop") }, false, "0.7.1"),
        };
        var engine = new SyncEngine(_store, () => backend);

        await engine.RunOnceAsync();

        (await _store.GetRemoteDevicesAsync()).Select(device => device.DeviceId)
            .Should().ContainSingle("本机不得进远端设备清单").Which.Should().Be("devB");
    }

    [Fact]
    public async Task RunOnce_NeverPurgesSelf_EvenWhenListLacksCaller()
    {
        // 终审 C2：设备被远端解绑（或中继重建）后，响应清单缺 caller——
        // 对账清退必须豁免本机，否则空闲设备的本地历史被整表删除（不可恢复）。
        await _store.UpsertUsageFactsAsync(new List<UsageFact>
        {
            new() { Day = "2026-06-19", Grain = UsageFactGrain.Full, TotalTokens = 10 },
        });

        var backend = new FakeBackend
        {
            PullResponder = _ => new SyncPullResponse(
                Seq: 3, new List<UsageFact>(), new List<SessionFact>(),
                new List<SyncDeviceInfo> { Device("devB") }, false, "0.7.1"),
        };
        var engine = new SyncEngine(_store, () => backend);

        var result = await engine.RunOnceAsync();

        result!.PurgedDeviceIds.Should().BeEmpty("本机不得被对账清退");
        (await _store.GetUsageFactsAsync()).Should().Contain(row => row.TotalTokens == 10, "本地历史完整保留");
    }

    [Fact]
    public async Task Disabled_NoBackend_NoRequests()
    {
        await _store.UpsertUsageFactsAsync(new List<UsageFact>
        {
            new() { Day = "2026-06-19", Grain = UsageFactGrain.Full, TotalTokens = 10 },
        });
        var backend = new FakeBackend();
        var engine = new SyncEngine(_store, () => null);

        var result = await engine.RunOnceAsync();

        result.Should().BeNull("未开启同步 → null，零出站（G3）");
        backend.PushCount.Should().Be(0);
        backend.PullSequences.Should().BeEmpty();
        backend.DeviceListQueries.Should().Be(0);
    }
}
