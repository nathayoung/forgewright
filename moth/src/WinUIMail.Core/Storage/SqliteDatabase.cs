using Microsoft.Data.Sqlite;

namespace WinUIMail.Core.Storage;

/// <summary>
/// What every store (mail, calendar, contacts, tasks, packages, agents) does the same way with its SQLite file:
/// opening it off the UI thread, running a statement, and creating or upgrading its tables.
/// </summary>
internal static class SqliteDatabase
{
    /// <summary>
    /// The connection string for a database file, created if it isn't there yet. <paramref name="foreignKeys"/> makes
    /// SQLite enforce the tables' REFERENCES clauses (and their ON DELETE CASCADE).
    /// </summary>
    public static string ConnectionString(string databasePath, bool foreignKeys = false) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            ForeignKeys = foreignKeys,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString();

    /// <summary>
    /// Opens a connection on a background thread. SQLite has no real async: Microsoft.Data.Sqlite's Async methods do
    /// their work before returning. Leaving the caller's thread here, before the first of them, keeps whole queries
    /// off the UI thread. Callers must await this with ConfigureAwait(false), so the rest of the query stays on the
    /// background thread too.
    /// </summary>
    public static async Task<SqliteConnection> OpenAsync(string connectionString, CancellationToken ct)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        return connection;
    }

    /// <summary>Runs a statement that returns no rows.</summary>
    public static async Task Exec(SqliteConnection db, string sql, CancellationToken ct, SqliteTransaction? tx = null)
    {
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>How many of the database's schema scripts have run (PRAGMA user_version).</summary>
    public static async Task<int> GetVersionAsync(SqliteConnection db, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }

    /// <summary>
    /// Creates or upgrades a database: turns on write-ahead logging, then runs the scripts that haven't run yet, each
    /// in its own transaction. PRAGMA user_version records how many have run, so a shipped script must never be
    /// edited; append a new one instead. <paramref name="name"/> names the database in the error for a file from a
    /// newer Moth, such as "Calendar".
    /// </summary>
    public static async Task UpgradeAsync(SqliteConnection db, IReadOnlyList<string> scripts, string name, CancellationToken ct)
    {
        await Exec(db, "PRAGMA journal_mode=WAL;", ct).ConfigureAwait(false);
        var version = await GetVersionAsync(db, ct).ConfigureAwait(false);
        if (version > scripts.Count)
            throw new InvalidOperationException(
                $"{name} database schema version {version} is newer than this app supports ({scripts.Count}).");

        for (var i = version; i < scripts.Count; i++)
        {
            await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);
            await Exec(db, scripts[i], ct, tx).ConfigureAwait(false);
            await Exec(db, $"PRAGMA user_version = {i + 1};", ct, tx).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
    }
}
