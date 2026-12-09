namespace Tokenmetry.Infrastructure.Tests.Cache;

using Microsoft.Data.Sqlite;
using Tokenmetry.Infrastructure.Cache;

/// <summary>
/// daemon 常驻写库 + tkm 查询同时读库（无头 CLI 设计 §5.3）：WAL 是持久设置，
/// busy_timeout 必须逐连接设置；连接串的 Default Timeout 兜底同步等待。
/// </summary>
public sealed class SqliteConcurrencyPragmaTests
{
    [Fact]
    public async Task Initialize_EnablesWalJournalMode()
    {
        var path = TempDbPath();
        var store = new SqliteUsageStore(path);
        await store.InitializeAsync();

        await using var connection = new SqliteConnection($"Data Source={path}");
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode;";
        Assert.Equal("wal", ((string?)await command.ExecuteScalarAsync())?.ToLowerInvariant());
    }

    [Fact]
    public void BuildConnectionString_UsesThirtySecondDefaultTimeout()
    {
        var text = SqliteUsageStore.BuildConnectionString("/tmp/x.db");
        Assert.Contains("Default Timeout=30", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OpenAsync_SetsBusyTimeout()
    {
        var store = new SqliteUsageStore(TempDbPath());
        await store.InitializeAsync();

        await using var connection = await store.OpenAsync(CancellationToken.None);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA busy_timeout;";
        Assert.Equal(30000L, Convert.ToInt64(await command.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task SecondWriter_WaitsForCommitInsteadOfFailing()
    {
        var path = TempDbPath();
        var store = new SqliteUsageStore(path);
        await store.InitializeAsync();

        await using var writer = new SqliteConnection($"Data Source={path}");
        await writer.OpenAsync();
        await using var transaction = (SqliteTransaction)await writer.BeginTransactionAsync();
        using (var insert = writer.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText =
                "INSERT INTO device_registry (device_id,name,created_at) VALUES ('x','x','2026-01-01')";
            await insert.ExecuteNonQueryAsync();
        }

        var secondWrite = Task.Run(async () =>
        {
            await using var connection = await store.OpenAsync(CancellationToken.None);
            using var command = connection.CreateCommand();
            command.CommandText =
                "INSERT INTO device_registry (device_id,name,created_at) VALUES ('y','y','2026-01-01')";
            return await command.ExecuteNonQueryAsync();
        });

        await Task.Delay(100);
        await transaction.CommitAsync();

        Assert.Equal(1, await secondWrite.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    private static string TempDbPath() =>
        Path.Combine(Path.GetTempPath(), $"tokenmetry-test-{Guid.NewGuid():N}.db");
}
