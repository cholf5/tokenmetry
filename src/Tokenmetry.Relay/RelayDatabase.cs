using Microsoft.Data.Sqlite;

namespace Tokenmetry.Relay;

/// <summary>
/// 中继 SQLite 存储（A4/A15）：刻意笨的"桶"——accounts / devices / usage_rows / session_rows +
/// leaderboard_settings / leaderboard_rollup（排行榜读模型，leaderboard 设计 §4.1）+
/// account_settings（应用设置同步，settings-sync 设计 §4.1）七表，
/// 幂等建表，无版本化迁移（自建部署可随时删库重建，客户端全量可重推）。
/// 账号级单调 seq 计数器住在 accounts.seq（行级变更账本的发号源，Task 6 消费）。
/// </summary>
internal sealed class RelayDatabase(string dbPath)
{
    public SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection($"Data Source={dbPath}");
        connection.Open();
        // busy_timeout 逐连接生效（EnsureCreated 只覆盖建库那一条）——push 写事务与 pull 读路径
        // 统一拿 5s 钳位重试，锁冲突不早早冒 "database is locked"。走连接池每次 Open 重设一次，开销可忽略。
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout=5000;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    public async Task EnsureCreatedAsync(CancellationToken ct = default)
    {
        await using var connection = OpenConnection();
        await ExecuteAsync(connection, """
            PRAGMA journal_mode=WAL;
            PRAGMA busy_timeout=5000;

            CREATE TABLE IF NOT EXISTS accounts (
                id TEXT PRIMARY KEY,
                kind TEXT NOT NULL,
                credential_hash TEXT NOT NULL UNIQUE,
                github_sub TEXT,
                display_name TEXT,
                avatar_url TEXT,
                created_at TEXT NOT NULL,
                seq INTEGER NOT NULL DEFAULT 0
            );
            CREATE UNIQUE INDEX IF NOT EXISTS idx_accounts_github_sub
                ON accounts (github_sub) WHERE github_sub IS NOT NULL;

            -- GitHub 多设备登录各自持 token（一次登录签发一条；明文不落库，SHA-256 落库）。
            -- shared 单租户仍走 accounts.credential_hash（A15）。
            CREATE TABLE IF NOT EXISTS account_tokens (
                account_id TEXT NOT NULL,
                credential_hash TEXT NOT NULL UNIQUE,
                created_at TEXT NOT NULL,
                PRIMARY KEY (account_id, credential_hash)
            );

            CREATE TABLE IF NOT EXISTS devices (
                account_id TEXT NOT NULL,
                device_id TEXT NOT NULL,
                name TEXT NOT NULL,
                last_seen_at TEXT NOT NULL,
                data_epoch INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (account_id, device_id)
            );

            CREATE TABLE IF NOT EXISTS usage_rows (
                account_id TEXT NOT NULL,
                device_id TEXT NOT NULL,
                day TEXT NOT NULL,
                grain TEXT NOT NULL,
                agent TEXT NOT NULL DEFAULT '',
                model TEXT NOT NULL DEFAULT '',
                provider TEXT NOT NULL DEFAULT '',
                project TEXT NOT NULL DEFAULT '',
                project_display_name TEXT NOT NULL DEFAULT '',
                host TEXT NOT NULL DEFAULT '',
                input_tokens INTEGER NOT NULL DEFAULT 0,
                output_tokens INTEGER NOT NULL DEFAULT 0,
                cache_creation_tokens INTEGER NOT NULL DEFAULT 0,
                cache_creation_ephemeral_5m_tokens INTEGER NOT NULL DEFAULT 0,
                cache_creation_ephemeral_1h_tokens INTEGER NOT NULL DEFAULT 0,
                cache_read_tokens INTEGER NOT NULL DEFAULT 0,
                total_tokens INTEGER NOT NULL DEFAULT 0,
                cost_usd TEXT,
                hourly_json TEXT,
                updated_at TEXT NOT NULL,
                seq INTEGER NOT NULL,
                PRIMARY KEY (account_id, device_id, day, grain, agent, model, provider, project, host)
            );
            CREATE INDEX IF NOT EXISTS idx_usage_rows_seq ON usage_rows (account_id, seq);

            CREATE TABLE IF NOT EXISTS session_rows (
                account_id TEXT NOT NULL,
                device_id TEXT NOT NULL,
                session_id TEXT NOT NULL,
                agent TEXT NOT NULL DEFAULT '',
                host TEXT NOT NULL DEFAULT '',
                project TEXT NOT NULL DEFAULT '',
                project_display_name TEXT NOT NULL DEFAULT '',
                dominant_model TEXT NOT NULL DEFAULT '',
                first_seen_at TEXT NOT NULL,
                last_seen_at TEXT NOT NULL,
                input_tokens INTEGER NOT NULL DEFAULT 0,
                output_tokens INTEGER NOT NULL DEFAULT 0,
                cache_creation_tokens INTEGER NOT NULL DEFAULT 0,
                cache_creation_ephemeral_5m_tokens INTEGER NOT NULL DEFAULT 0,
                cache_creation_ephemeral_1h_tokens INTEGER NOT NULL DEFAULT 0,
                cache_read_tokens INTEGER NOT NULL DEFAULT 0,
                total_tokens INTEGER NOT NULL DEFAULT 0,
                cost_usd TEXT,
                updated_at TEXT NOT NULL,
                seq INTEGER NOT NULL,
                PRIMARY KEY (account_id, session_id)
            );
            CREATE INDEX IF NOT EXISTS idx_session_rows_seq ON session_rows (account_id, seq);

            -- 排行榜读模型（leaderboard 设计 §4.1 原文；幂等补表即用，L5）
            -- opt-in 状态与展示名（账号级；独立于 accounts 表 = 旧库补表即用，且删行即退出）
            CREATE TABLE IF NOT EXISTS leaderboard_settings (
                account_id   TEXT PRIMARY KEY,
                opt_in       INTEGER NOT NULL DEFAULT 0,
                display_name TEXT,                    -- NULL = 用 accounts.display_name 默认
                updated_at   TEXT NOT NULL
            );

            -- 账号 × 日 物化聚合（relay 设计 §5 读模型）；只含 token/成本两个指标列，无项目/会话/模型维度
            CREATE TABLE IF NOT EXISTS leaderboard_rollup (
                account_id   TEXT NOT NULL,
                day          TEXT NOT NULL,           -- yyyy-MM-dd（客户端本地分桶文本，原样）
                total_tokens INTEGER NOT NULL DEFAULT 0,
                cost_usd     TEXT,                    -- TEXT decimal，同 usage_rows 口径；全空 = NULL
                updated_at   TEXT NOT NULL,
                PRIMARY KEY (account_id, day)
            );
            CREATE INDEX IF NOT EXISTS idx_leaderboard_rollup_day ON leaderboard_rollup (day);

            -- 应用设置跨设备同步（settings-sync 设计 §4.1；幂等补表即用）。
            -- 逐 key 的纯偏好文本；updated_at 由服务端在写入时赋值（S3：不用设备时钟）。
            CREATE TABLE IF NOT EXISTS account_settings (
                account_id TEXT NOT NULL,
                key        TEXT NOT NULL,
                value      TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                PRIMARY KEY (account_id, key)
            );
            """, ct);

        await UpgradeHostDimensionAsync(connection, ct);
    }

    /// <summary>
    /// host 维度的前向升级（relay 刻意无版本化迁移：探测列 → 缺就补）。
    /// usage_rows 的 host 进入主键，SQLite 不能 ALTER 主键——旧库整表重建并把历史行回填 ''；
    /// session_rows / devices 只是补属性列。旧设备的 data_epoch 从 0 开始，等客户端升级后推整份
    /// 快照再 +1（其它设备届时清本地旧副本）。
    /// </summary>
    private static async Task UpgradeHostDimensionAsync(SqliteConnection connection, CancellationToken ct)
    {
        var usageColumns = await ReadColumnsAsync(connection, "usage_rows", ct);
        if (!usageColumns.Contains("host"))
        {
            await ExecuteAsync(connection, """
                CREATE TABLE usage_rows_new (
                    account_id TEXT NOT NULL,
                    device_id TEXT NOT NULL,
                    day TEXT NOT NULL,
                    grain TEXT NOT NULL,
                    agent TEXT NOT NULL DEFAULT '',
                    model TEXT NOT NULL DEFAULT '',
                    provider TEXT NOT NULL DEFAULT '',
                    project TEXT NOT NULL DEFAULT '',
                    project_display_name TEXT NOT NULL DEFAULT '',
                    host TEXT NOT NULL DEFAULT '',
                    input_tokens INTEGER NOT NULL DEFAULT 0,
                    output_tokens INTEGER NOT NULL DEFAULT 0,
                    cache_creation_tokens INTEGER NOT NULL DEFAULT 0,
                    cache_creation_ephemeral_5m_tokens INTEGER NOT NULL DEFAULT 0,
                    cache_creation_ephemeral_1h_tokens INTEGER NOT NULL DEFAULT 0,
                    cache_read_tokens INTEGER NOT NULL DEFAULT 0,
                    total_tokens INTEGER NOT NULL DEFAULT 0,
                    cost_usd TEXT,
                    hourly_json TEXT,
                    updated_at TEXT NOT NULL,
                    seq INTEGER NOT NULL,
                    PRIMARY KEY (account_id, device_id, day, grain, agent, model, provider, project, host)
                );

                INSERT INTO usage_rows_new (
                    account_id, device_id, day, grain, agent, model, provider, project, project_display_name, host,
                    input_tokens, output_tokens, cache_creation_tokens,
                    cache_creation_ephemeral_5m_tokens, cache_creation_ephemeral_1h_tokens,
                    cache_read_tokens, total_tokens, cost_usd, updated_at, seq)
                SELECT account_id, device_id, day, grain, agent, model, provider, project, project_display_name, '',
                    input_tokens, output_tokens, cache_creation_tokens,
                    cache_creation_ephemeral_5m_tokens, cache_creation_ephemeral_1h_tokens,
                    cache_read_tokens, total_tokens, cost_usd, updated_at, seq
                FROM usage_rows;

                DROP TABLE usage_rows;
                ALTER TABLE usage_rows_new RENAME TO usage_rows;
                CREATE INDEX IF NOT EXISTS idx_usage_rows_seq ON usage_rows (account_id, seq);
                """, ct);
        }

        var sessionColumns = await ReadColumnsAsync(connection, "session_rows", ct);
        if (!sessionColumns.Contains("host"))
        {
            await ExecuteAsync(connection, "ALTER TABLE session_rows ADD COLUMN host TEXT NOT NULL DEFAULT ''", ct);
        }

        var deviceColumns = await ReadColumnsAsync(connection, "devices", ct);
        if (!deviceColumns.Contains("data_epoch"))
        {
            await ExecuteAsync(connection, "ALTER TABLE devices ADD COLUMN data_epoch INTEGER NOT NULL DEFAULT 0", ct);
        }

        // 小时分布透传列（D-027 单日趋势）：属性列，不进主键。旧库补列即用；
        // 旧客户端不推该属性（NULL），新客户端升级后随 LWW 行更新自然带上。
        var usageColumnsAfterUpgrade = await ReadColumnsAsync(connection, "usage_rows", ct);
        if (!usageColumnsAfterUpgrade.Contains("hourly_json"))
        {
            await ExecuteAsync(connection, "ALTER TABLE usage_rows ADD COLUMN hourly_json TEXT", ct);
        }
    }

    private static async Task<HashSet<string>> ReadColumnsAsync(
        SqliteConnection connection, string table, CancellationToken ct)
    {
        using var cmd = connection.CreateCommand();
        // table 只来自本类常量，无注入面。
        cmd.CommandText = $"PRAGMA table_info({table})";
        using var reader = await cmd.ExecuteReaderAsync(ct);
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync(ct))
        {
            if (!reader.IsDBNull(1))
            {
                columns.Add(reader.GetString(1));
            }
        }

        return columns;
    }

    /// <summary>
    /// 单租户自举（A15）：TOKENMETRY_RELAY_TOKEN 的 SHA-256 即唯一账号凭据。
    /// INSERT OR IGNORE：同 token 重启复用既有账号。换 token = 重签——其他 shared 账号
    /// 连同其行/设备/token 一并退役（终审 I4：泄露轮换必须真正撤销旧凭据）。
    /// </summary>
    public static async Task BootstrapSharedAccountAsync(RelayDatabase database, string token, CancellationToken ct = default)
    {
        await using var connection = database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);

        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = transaction;
            cmd.CommandText = """
                INSERT OR IGNORE INTO accounts (id, kind, credential_hash, github_sub, display_name, avatar_url, created_at, seq)
                VALUES ($id, 'shared', $hash, NULL, 'self-hosted', NULL, $now, 0)
                """;
            cmd.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
            cmd.Parameters.AddWithValue("$hash", RelayAuth.HashToken(token));
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        // 退役旧 shared 账号（新账号之外的全部）：级联清行/设备/token，凭据随之失效。
        foreach (var sql in new[]
                 {
                     "DELETE FROM usage_rows WHERE account_id IN (SELECT id FROM accounts WHERE kind = 'shared' AND credential_hash <> $hash)",
                     "DELETE FROM session_rows WHERE account_id IN (SELECT id FROM accounts WHERE kind = 'shared' AND credential_hash <> $hash)",
                     "DELETE FROM leaderboard_settings WHERE account_id IN (SELECT id FROM accounts WHERE kind = 'shared' AND credential_hash <> $hash)",
                     "DELETE FROM leaderboard_rollup WHERE account_id IN (SELECT id FROM accounts WHERE kind = 'shared' AND credential_hash <> $hash)",
                     "DELETE FROM account_settings WHERE account_id IN (SELECT id FROM accounts WHERE kind = 'shared' AND credential_hash <> $hash)",
                     "DELETE FROM devices WHERE account_id IN (SELECT id FROM accounts WHERE kind = 'shared' AND credential_hash <> $hash)",
                     "DELETE FROM account_tokens WHERE account_id IN (SELECT id FROM accounts WHERE kind = 'shared' AND credential_hash <> $hash)",
                     "DELETE FROM accounts WHERE kind = 'shared' AND credential_hash <> $hash",
                 })
        {
            using var delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = sql;
            delete.Parameters.AddWithValue("$hash", RelayAuth.HashToken(token));
            await delete.ExecuteNonQueryAsync(ct);
        }

        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// GitHub 身份 upsert（kind='github'）：首次登录建账号，再次登录更新资料并追加签发 token。
    /// token 明文不落库——credential_hash 是唯一凭据痕迹。
    /// </summary>
    public async Task UpsertGitHubAccountAsync(string githubSub, string? login, string? avatarUrl, string credentialHash, CancellationToken ct = default)
    {
        await using var connection = OpenConnection();
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);

        string? accountId;
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = transaction;
            cmd.CommandText = "SELECT id FROM accounts WHERE github_sub = $sub";
            cmd.Parameters.AddWithValue("$sub", githubSub);
            accountId = await cmd.ExecuteScalarAsync(ct) as string;
        }

        if (accountId is null)
        {
            accountId = Guid.NewGuid().ToString("N");
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO accounts (id, kind, credential_hash, github_sub, display_name, avatar_url, created_at, seq)
                VALUES ($id, 'github', $hash, $sub, $login, $avatar, $now, 0)
                """;
            insert.Parameters.AddWithValue("$id", accountId);
            insert.Parameters.AddWithValue("$hash", credentialHash);
            insert.Parameters.AddWithValue("$sub", githubSub);
            insert.Parameters.AddWithValue("$login", (object?)login ?? DBNull.Value);
            insert.Parameters.AddWithValue("$avatar", (object?)avatarUrl ?? DBNull.Value);
            insert.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            await insert.ExecuteNonQueryAsync(ct);
        }
        else
        {
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE accounts SET credential_hash = $hash, display_name = $login, avatar_url = $avatar WHERE id = $id
                """;
            update.Parameters.AddWithValue("$hash", credentialHash);
            update.Parameters.AddWithValue("$login", (object?)login ?? DBNull.Value);
            update.Parameters.AddWithValue("$avatar", (object?)avatarUrl ?? DBNull.Value);
            update.Parameters.AddWithValue("$id", accountId);
            await update.ExecuteNonQueryAsync(ct);
        }

        using var tokenInsert = connection.CreateCommand();
        tokenInsert.Transaction = transaction;
        tokenInsert.CommandText = """
            INSERT OR IGNORE INTO account_tokens (account_id, credential_hash, created_at) VALUES ($id, $hash, $now)
            """;
        tokenInsert.Parameters.AddWithValue("$id", accountId);
        tokenInsert.Parameters.AddWithValue("$hash", credentialHash);
        tokenInsert.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        await tokenInsert.ExecuteNonQueryAsync(ct);

        await transaction.CommitAsync(ct);
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql, CancellationToken ct)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
