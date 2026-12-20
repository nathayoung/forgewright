using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace WinUIMail.Core.Todo;

/// <summary>
/// Local SQLite copy of each account's to-do lists and tasks, plus the "On this PC" list. Its own file
/// (tasks.db, next to mail.db). Each call opens a pooled connection, so one instance can be shared.
/// </summary>
public sealed class TodoStore
{
    // Ordered schema scripts; PRAGMA user_version records how many have run. Never edit a shipped one.
    private static readonly string[] Migrations =
    [
        """
        CREATE TABLE lists (
            id          INTEGER PRIMARY KEY AUTOINCREMENT,
            account_id  TEXT NOT NULL,
            remote_id   TEXT,
            name        TEXT NOT NULL,
            is_default  INTEGER NOT NULL DEFAULT 0,
            UNIQUE (account_id, remote_id)
        );

        CREATE TABLE tasks (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            list_id       INTEGER NOT NULL REFERENCES lists(id) ON DELETE CASCADE,
            remote_id     TEXT,
            etag          TEXT,
            title         TEXT NOT NULL DEFAULT '',
            notes         TEXT,
            due           TEXT,
            is_completed  INTEGER NOT NULL DEFAULT 0,
            completed_utc INTEGER,
            is_important  INTEGER NOT NULL DEFAULT 0,
            updated_utc   INTEGER NOT NULL DEFAULT 0,
            UNIQUE (list_id, remote_id)
        );
        CREATE INDEX ix_tasks_list ON tasks(list_id);
        """,
    ];

    private readonly string _connectionString;

    public TodoStore(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            ForeignKeys = true,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString();
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        return connection;
    }

    /// <summary>Raised after anything in the store changed.</summary>
    public event EventHandler? Changed;

    /// <summary>Creates or upgrades the schema, and makes sure the On this PC list exists. Call once at startup.</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await Exec(db, "PRAGMA journal_mode=WAL;", ct).ConfigureAwait(false);

        await using var get = db.CreateCommand();
        get.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(await get.ExecuteScalarAsync(ct).ConfigureAwait(false));
        if (version > Migrations.Length)
            throw new InvalidOperationException(
                $"Tasks database schema version {version} is newer than this app supports ({Migrations.Length}).");

        for (var i = version; i < Migrations.Length; i++)
        {
            await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);
            await Exec(db, Migrations[i], ct, tx).ConfigureAwait(false);
            await Exec(db, $"PRAGMA user_version = {i + 1};", ct, tx).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }

        await using var local = db.CreateCommand();
        local.CommandText = """
            INSERT INTO lists (account_id, remote_id, name, is_default)
            SELECT $a, NULL, 'On this PC', 1
            WHERE NOT EXISTS (SELECT 1 FROM lists WHERE account_id = $a);
            """;
        local.Parameters.AddWithValue("$a", TodoList.LocalAccount.ToString());
        await local.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------- lists

    public async Task<IReadOnlyList<TodoList>> GetListsAsync(CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id, account_id, remote_id, name, is_default FROM lists ORDER BY id;";
        var list = new List<TodoList>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new TodoList
            {
                Id = r.GetInt64(0),
                AccountId = Guid.Parse(r.GetString(1)),
                RemoteId = r.IsDBNull(2) ? null : r.GetString(2),
                Name = r.GetString(3),
                IsDefault = r.GetInt64(4) != 0,
            });
        }
        return list;
    }

    public async Task<TodoList?> GetListAsync(long id, CancellationToken ct = default) =>
        (await GetListsAsync(ct).ConfigureAwait(false)).FirstOrDefault(l => l.Id == id);

    /// <summary>
    /// Makes an account's stored lists match <paramref name="lists"/> from the server (keeping local ids; lists that are
    /// gone are deleted with their tasks). Returns the stored lists.
    /// </summary>
    public async Task<IReadOnlyList<TodoList>> ReplaceListsAsync(Guid accountId, IEnumerable<TodoList> lists, CancellationToken ct = default)
    {
        var incoming = lists.Where(l => l.RemoteId is not null).GroupBy(l => l.RemoteId).Select(g => g.First()).ToList();
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);
        var existing = await RemoteIdsAsync(db, tx, "SELECT id, remote_id FROM lists WHERE account_id = $p AND remote_id IS NOT NULL;",
            accountId.ToString(), ct).ConfigureAwait(false);

        foreach (var l in incoming)
        {
            await using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            if (existing.Remove(l.RemoteId!, out var id))
            {
                cmd.CommandText = "UPDATE lists SET name = $n, is_default = $d WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", id);
            }
            else
            {
                cmd.CommandText = "INSERT INTO lists (account_id, remote_id, name, is_default) VALUES ($a, $r, $n, $d);";
                cmd.Parameters.AddWithValue("$a", accountId.ToString());
                cmd.Parameters.AddWithValue("$r", l.RemoteId);
            }
            cmd.Parameters.AddWithValue("$n", l.Name);
            cmd.Parameters.AddWithValue("$d", l.IsDefault ? 1 : 0);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        foreach (var gone in existing.Values)
        {
            await using var del = db.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM lists WHERE id = $id;";
            del.Parameters.AddWithValue("$id", gone);
            await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
        return (await GetListsAsync(ct).ConfigureAwait(false)).Where(l => l.AccountId == accountId).ToList();
    }

    /// <summary>Forgets an account's lists and tasks (the account was removed from Moth). Nothing changes online.</summary>
    public async Task RemoveAccountAsync(Guid accountId, CancellationToken ct = default)
    {
        if (accountId == TodoList.LocalAccount) return;
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM lists WHERE account_id = $a;";
        cmd.Parameters.AddWithValue("$a", accountId.ToString());
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------- tasks

    /// <summary>Tasks of one list, or of every list (null).</summary>
    public async Task<IReadOnlyList<TodoItem>> GetTasksAsync(long? listId = null, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = listId is null ? "SELECT * FROM tasks;" : "SELECT * FROM tasks WHERE list_id = $l;";
        if (listId is { } l) cmd.Parameters.AddWithValue("$l", l);
        var list = new List<TodoItem>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    public async Task<TodoItem?> GetTaskAsync(long id, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT * FROM tasks WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Read(r) : null;
    }

    /// <summary>
    /// Makes a list's stored tasks match <paramref name="tasks"/> from the server. When <paramref name="keepStars"/> is
    /// true (Google Tasks, which has no star), each task keeps the star it was given on this PC.
    /// </summary>
    public async Task ReplaceTasksAsync(long listId, IEnumerable<TodoItem> tasks, bool keepStars, CancellationToken ct = default)
    {
        var incoming = tasks.Where(t => t.RemoteId is not null).GroupBy(t => t.RemoteId).Select(g => g.First()).ToList();
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);

        var existing = new Dictionary<string, (long Id, bool Star)>(StringComparer.Ordinal);
        await using (var get = db.CreateCommand())
        {
            get.Transaction = tx;
            get.CommandText = "SELECT id, remote_id, is_important FROM tasks WHERE list_id = $l AND remote_id IS NOT NULL;";
            get.Parameters.AddWithValue("$l", listId);
            await using var r = await get.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false)) existing[r.GetString(1)] = (r.GetInt64(0), r.GetInt64(2) != 0);
        }

        foreach (var t in incoming)
        {
            var known = existing.Remove(t.RemoteId!, out var old);
            var row = t with
            {
                ListId = listId,
                Id = known ? old.Id : 0,
                IsImportant = keepStars ? known && old.Star : t.IsImportant,
            };
            await WriteAsync(db, tx, row, ct).ConfigureAwait(false);
        }

        foreach (var gone in existing.Values)
        {
            await using var del = db.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM tasks WHERE id = $id;";
            del.Parameters.AddWithValue("$id", gone.Id);
            await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Adds (Id 0) or changes a task and returns it with its id.</summary>
    public async Task<TodoItem> SaveTaskAsync(TodoItem task, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);
        var id = await WriteAsync(db, tx, task, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
        return task with { Id = id };
    }

    public async Task DeleteTaskAsync(long id, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM tasks WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<long> WriteAsync(SqliteConnection db, SqliteTransaction tx, TodoItem t, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = t.Id == 0
            ? """
              INSERT INTO tasks (list_id, remote_id, etag, title, notes, due, is_completed, completed_utc, is_important, updated_utc)
              VALUES ($l, $r, $e, $t, $n, $d, $c, $cu, $i, $u) RETURNING id;
              """
            : """
              UPDATE tasks SET list_id = $l, remote_id = $r, etag = $e, title = $t, notes = $n, due = $d, is_completed = $c,
                  completed_utc = $cu, is_important = $i, updated_utc = $u
              WHERE id = $id RETURNING id;
              """;
        cmd.Parameters.AddWithValue("$id", t.Id);
        cmd.Parameters.AddWithValue("$l", t.ListId);
        cmd.Parameters.AddWithValue("$r", (object?)t.RemoteId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$e", (object?)t.ETag ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$t", t.Title);
        cmd.Parameters.AddWithValue("$n", (object?)t.Notes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$d", t.Due is { } d ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : DBNull.Value);
        cmd.Parameters.AddWithValue("$c", t.IsCompleted ? 1 : 0);
        cmd.Parameters.AddWithValue("$cu", t.CompletedUtc is { } cu ? cu.ToUnixTimeMilliseconds() : DBNull.Value);
        cmd.Parameters.AddWithValue("$i", t.IsImportant ? 1 : 0);
        cmd.Parameters.AddWithValue("$u", t.UpdatedUtc.ToUnixTimeMilliseconds());
        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is null ? throw new InvalidOperationException("That task isn't there any more.") : Convert.ToInt64(result);
    }

    private static TodoItem Read(DbDataReader r)
    {
        string? S(string name) => r[name] is string s ? s : null;
        return new TodoItem
        {
            Id = Convert.ToInt64(r["id"]),
            ListId = Convert.ToInt64(r["list_id"]),
            RemoteId = S("remote_id"),
            ETag = S("etag"),
            Title = S("title") ?? "",
            Notes = S("notes"),
            Due = S("due") is { } d && DateOnly.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null,
            IsCompleted = Convert.ToInt64(r["is_completed"]) != 0,
            CompletedUtc = r["completed_utc"] is long cu ? DateTimeOffset.FromUnixTimeMilliseconds(cu) : null,
            IsImportant = Convert.ToInt64(r["is_important"]) != 0,
            UpdatedUtc = DateTimeOffset.FromUnixTimeMilliseconds(Convert.ToInt64(r["updated_utc"])),
        };
    }

    private static async Task<Dictionary<string, long>> RemoteIdsAsync(SqliteConnection db, SqliteTransaction tx, string sql, string param,
        CancellationToken ct)
    {
        var map = new Dictionary<string, long>(StringComparer.Ordinal);
        await using var get = db.CreateCommand();
        get.Transaction = tx;
        get.CommandText = sql;
        get.Parameters.AddWithValue("$p", param);
        await using var r = await get.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) map[r.GetString(1)] = r.GetInt64(0);
        return map;
    }

    private static async Task Exec(SqliteConnection db, string sql, CancellationToken ct, SqliteTransaction? tx = null)
    {
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
