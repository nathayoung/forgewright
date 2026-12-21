using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace WinUIMail.Core.Agents;

/// <summary>
/// The connected agents and what they did, in agents.db next to mail.db. The file is only made or opened when
/// something is first asked, so it isn't there for people who never turn agents on.
/// </summary>
public sealed class AgentStore
{
    public static readonly TimeSpan KeepActivity = TimeSpan.FromDays(30);

    // Ordered schema scripts; PRAGMA user_version records how many have run. Never edit a shipped one.
    private static readonly string[] Migrations =
    [
        """
        CREATE TABLE agents (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            name          TEXT NOT NULL,
            level         INTEGER NOT NULL,
            accounts      TEXT NOT NULL,
            key_hash      TEXT NOT NULL UNIQUE,
            last_used_utc INTEGER
        );
        CREATE TABLE activity (
            id         INTEGER PRIMARY KEY AUTOINCREMENT,
            at_utc     INTEGER NOT NULL,
            agent_name TEXT NOT NULL,
            text       TEXT NOT NULL
        );
        """,
    ];

    private readonly string _connectionString;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _ready;

    public AgentStore(string databasePath) =>
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();

    public async Task<IReadOnlyList<AgentConnection>> GetAgentsAsync(CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = Command(db, "SELECT * FROM agents ORDER BY name, id;");
        return await ReadAsync(cmd, ct).ConfigureAwait(false);
    }

    /// <summary>Connects an agent. The key is returned this once; only its hash is kept.</summary>
    public async Task<(AgentConnection Agent, string Key)> AddAsync(string name, AgentLevel level, IEnumerable<Guid> accounts, CancellationToken ct = default)
    {
        var key = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var shared = accounts.ToHashSet();
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = Command(db, "INSERT INTO agents (name, level, accounts, key_hash) VALUES ($n, $l, $a, $k) RETURNING id;",
            ("$n", name.Trim()), ("$l", (int)level), ("$a", string.Join(',', shared)), ("$k", Hash(key)));
        var id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
        return (new AgentConnection(id, name.Trim(), level, shared), key);
    }

    /// <summary>Saves an agent's name, level and accounts.</summary>
    public async Task UpdateAsync(AgentConnection agent, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = Command(db, "UPDATE agents SET name = $n, level = $l, accounts = $a WHERE id = $id;",
            ("$n", agent.Name.Trim()), ("$l", (int)agent.Level), ("$a", string.Join(',', agent.Accounts)), ("$id", agent.Id));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Disconnects an agent: its key stops working. Its activity stays.</summary>
    public async Task RemoveAsync(long id, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = Command(db, "DELETE FROM agents WHERE id = $id;", ("$id", id));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<AgentConnection?> FindByKeyAsync(string key, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = Command(db, "SELECT * FROM agents WHERE key_hash = $k;", ("$k", Hash(key)));
        return (await ReadAsync(cmd, ct).ConfigureAwait(false)).FirstOrDefault();
    }

    /// <summary>Notes what an agent did, and forgets activity older than <see cref="KeepActivity"/>.</summary>
    public async Task LogAsync(AgentConnection agent, string text, DateTimeOffset now, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = Command(db, """
            INSERT INTO activity (at_utc, agent_name, text) VALUES ($now, $n, $t);
            UPDATE agents SET last_used_utc = $now WHERE id = $id;
            DELETE FROM activity WHERE at_utc < $old;
            """,
            ("$now", now.ToUnixTimeMilliseconds()), ("$n", agent.Name), ("$t", text), ("$id", agent.Id),
            ("$old", (now - KeepActivity).ToUnixTimeMilliseconds()));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>What agents did, newest first.</summary>
    public async Task<IReadOnlyList<AgentActivity>> GetActivityAsync(int limit, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = Command(db, "SELECT at_utc, agent_name, text FROM activity ORDER BY at_utc DESC, id DESC LIMIT $l;", ("$l", limit));
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<AgentActivity>();
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(new AgentActivity(DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0)), r.GetString(1), r.GetString(2)));
        return list;
    }

    private static string Hash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private static async Task<IReadOnlyList<AgentConnection>> ReadAsync(SqliteCommand cmd, CancellationToken ct)
    {
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<AgentConnection>();
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            var used = r.GetOrdinal("last_used_utc");
            list.Add(new AgentConnection(r.GetInt64(r.GetOrdinal("id")), r.GetString(r.GetOrdinal("name")), (AgentLevel)r.GetInt32(r.GetOrdinal("level")),
                r.GetString(r.GetOrdinal("accounts")).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToHashSet(),
                r.IsDBNull(used) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(used))));
        }

        return list;
    }

    private static SqliteCommand Command(SqliteConnection db, string sql, params (string Name, object Value)[] values)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in values) cmd.Parameters.AddWithValue(name, value);
        return cmd;
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_ready)
            {
                await UpgradeAsync(ct).ConfigureAwait(false);
                _ready = true;
            }
        }
        finally
        {
            _gate.Release();
        }

        return await Storage.BackgroundConnection.OpenAsync(_connectionString, ct).ConfigureAwait(false);
    }

    private async Task UpgradeAsync(CancellationToken ct)
    {
        await using var db = await Storage.BackgroundConnection.OpenAsync(_connectionString, ct).ConfigureAwait(false);
        await using var wal = Command(db, "PRAGMA journal_mode=WAL;");
        await wal.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await using var get = Command(db, "PRAGMA user_version;");
        var version = Convert.ToInt32(await get.ExecuteScalarAsync(ct).ConfigureAwait(false));
        if (version > Migrations.Length)
            throw new InvalidOperationException($"Agent database schema version {version} is newer than this app supports ({Migrations.Length}).");

        for (var i = version; i < Migrations.Length; i++)
        {
            await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using var up = Command(db, $"{Migrations[i]} PRAGMA user_version = {i + 1};");
            up.Transaction = tx;
            await up.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
    }
}
