namespace Tokenmetry.Cli.Tests.Daemon;

using Tokenmetry.Cli.Daemon;
using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;
using Tokenmetry.Core.Sync;
using Tokenmetry.Infrastructure.Cache;

public sealed class DaemonSyncWorkerTests
{
    [Fact]
    public async Task RunOnce_RegistersBeforePull_AndSkipsWhenDisabled()
    {
        var calls = new List<string>();
        var backend = new FakeSyncBackend(calls);
        var (_, paths, _, _) = TestApp.Create();
        var store = new SqliteUsageStore(paths.CacheDbPath);
        await store.InitializeAsync();

        var disabled = new AppSettings { SyncEnabled = false };
        var worker = new DaemonSyncWorker(
            store, () => disabled, () => backend,
            (_, _) => { calls.Add("register"); return Task.CompletedTask; },
            () => DateTimeOffset.UtcNow);

        Assert.Null(await worker.RunOnceAsync(CancellationToken.None));
        Assert.Empty(calls);

        var enabled = new AppSettings
        {
            SyncEnabled = true,
            SyncEndpoint = "http://r",
            SyncToken = "t",
        };
        var worker2 = new DaemonSyncWorker(
            store, () => enabled, () => backend,
            (_, _) => { calls.Add("register"); return Task.CompletedTask; },
            () => DateTimeOffset.UtcNow);

        await worker2.RunOnceAsync(CancellationToken.None);

        Assert.Equal(["register", "pull", "push"], calls);
        Assert.True(enabled.SyncEnabled);
        Assert.Null(worker2.LastError);
    }

    [Fact]
    public async Task RunOnce_ReregistersWhenDeviceNameChanges()
    {
        var calls = new List<string>();
        var backend = new FakeSyncBackend(calls);
        var (_, paths, _, _) = TestApp.Create();
        var store = new SqliteUsageStore(paths.CacheDbPath);
        await store.InitializeAsync();
        await store.SetLocalDeviceNameAsync("old-name", CancellationToken.None);

        var settings = new AppSettings { SyncEnabled = true, SyncEndpoint = "http://r", SyncToken = "t" };
        var worker = new DaemonSyncWorker(
            store, () => settings, () => backend,
            (_, _) => { calls.Add("register"); return Task.CompletedTask; },
            () => DateTimeOffset.UtcNow);

        await worker.RunOnceAsync(CancellationToken.None);
        await store.SetLocalDeviceNameAsync("new-name", CancellationToken.None);
        await worker.RunOnceAsync(CancellationToken.None);

        Assert.Equal(2, calls.Count(call => call == "register"));
    }

    [Fact]
    public async Task RunOnce_OnFailure_RecordsErrorAndRethrows()
    {
        var (_, paths, _, _) = TestApp.Create();
        var store = new SqliteUsageStore(paths.CacheDbPath);
        await store.InitializeAsync();
        var settings = new AppSettings { SyncEnabled = true, SyncEndpoint = "http://r", SyncToken = "t" };
        var worker = new DaemonSyncWorker(
            store, () => settings, () => new ThrowingBackend(),
            (_, _) => Task.CompletedTask, () => DateTimeOffset.UtcNow);

        await Assert.ThrowsAsync<HttpRequestException>(() => worker.RunOnceAsync(CancellationToken.None));

        Assert.Contains("401", worker.LastError);
        Assert.True(settings.SyncEnabled);
    }

    private sealed class FakeSyncBackend(List<string> calls) : ISyncBackend
    {
        public Task PushAsync(SyncPushRequest request, CancellationToken ct = default)
        {
            calls.Add("push");
            return Task.CompletedTask;
        }

        public Task<SyncPullResponse> PullAsync(long sinceSeq, CancellationToken ct = default)
        {
            calls.Add("pull");
            return Task.FromResult(new SyncPullResponse(
                0, Array.Empty<UsageFact>(), Array.Empty<SessionFact>(),
                Array.Empty<SyncDeviceInfo>(), HasMore: false, ServerVersion: "0.7.3"));
        }

        public Task<SyncDeviceListResponse> GetDevicesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task RenameDeviceAsync(string deviceId, string name, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RemoveDeviceAsync(string deviceId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAccountAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LeaderboardPreferenceResponse> GetLeaderboardPreferenceAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LeaderboardPreferenceResponse> SetLeaderboardPreferenceAsync(LeaderboardPreferenceRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SyncedSetting>> GetSettingsAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SyncedSetting>> PutSettingsAsync(IReadOnlyList<SyncedSettingUpdate> settings, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class ThrowingBackend : ISyncBackend
    {
        public Task PushAsync(SyncPushRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SyncPullResponse> PullAsync(long sinceSeq, CancellationToken ct = default) =>
            throw new HttpRequestException("401 Unauthorized");
        public Task<SyncDeviceListResponse> GetDevicesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task RenameDeviceAsync(string deviceId, string name, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RemoveDeviceAsync(string deviceId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAccountAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LeaderboardPreferenceResponse> GetLeaderboardPreferenceAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LeaderboardPreferenceResponse> SetLeaderboardPreferenceAsync(LeaderboardPreferenceRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SyncedSetting>> GetSettingsAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SyncedSetting>> PutSettingsAsync(IReadOnlyList<SyncedSettingUpdate> settings, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
