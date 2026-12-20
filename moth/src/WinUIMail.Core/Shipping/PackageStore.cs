using System.Data.Common;
using Microsoft.Data.Sqlite;

namespace WinUIMail.Core.Shipping;

/// <summary>
/// The tracked packages and which emails have been looked at, in their own SQLite file
/// (packages.db, next to mail.db) so this schema changes independently of mail and calendar.
/// Each call opens a pooled connection, so one instance can be shared.
/// </summary>
public sealed class PackageStore
{
    // Ordered schema scripts; PRAGMA user_version records how many have run. Never edit a shipped one.
    private static readonly string[] Migrations =
    [
        """
        CREATE TABLE packages (
            id              INTEGER PRIMARY KEY AUTOINCREMENT,
            tracking_number TEXT NOT NULL UNIQUE,
            carrier         INTEGER NOT NULL DEFAULT 0,
            name            TEXT,
            sender          TEXT,
            subject         TEXT,
            status          INTEGER NOT NULL DEFAULT 0,
            updated_utc     INTEGER NOT NULL,
            added_utc       INTEGER NOT NULL,
            account_id      TEXT,
            mail_message_id INTEGER,
            is_manual       INTEGER NOT NULL DEFAULT 0,
            is_hidden       INTEGER NOT NULL DEFAULT 0
        );

        -- Emails already searched for tracking numbers, by Message-ID header (or folder and UID).
        CREATE TABLE scanned_messages (
            message_key TEXT PRIMARY KEY,
            scanned_utc INTEGER NOT NULL
        );
        """,

        // 2: the first rules read numbers inside web links (an Amazon email's product link came out as a
        // FedEx package) and missed Amazon orders. Forget what they found so recent mail is read again.
        // Packages typed in, and packages the person removed (so they stay removed), are kept.
        """
        DELETE FROM packages WHERE is_manual = 0 AND is_hidden = 0;
        DELETE FROM scanned_messages;
        """,
    ];

    private readonly string _connectionString;

    public PackageStore(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString();
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        return connection;
    }

    /// <summary>Creates or upgrades the schema. Call once at startup.</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await Exec(db, "PRAGMA journal_mode=WAL;", ct).ConfigureAwait(false);

        await using var get = db.CreateCommand();
        get.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(await get.ExecuteScalarAsync(ct).ConfigureAwait(false));
        if (version > Migrations.Length)
            throw new InvalidOperationException(
                $"Package database schema version {version} is newer than this app supports ({Migrations.Length}).");

        for (var i = version; i < Migrations.Length; i++)
        {
            await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);
            await Exec(db, Migrations[i], ct, tx).ConfigureAwait(false);
            await Exec(db, $"PRAGMA user_version = {i + 1};", ct, tx).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
    }

    // ---------------------------------------------------------------- packages

    /// <summary>All packages the person hasn't removed, most recently updated first.</summary>
    public async Task<IReadOnlyList<TrackedPackage>> GetPackagesAsync(bool includeHidden = false, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = $"SELECT * FROM packages {(includeHidden ? "" : "WHERE is_hidden = 0")} ORDER BY updated_utc DESC, id DESC;";
        return await ReadAsync(cmd, ct).ConfigureAwait(false);
    }

    public async Task<TrackedPackage?> GetPackageAsync(string trackingNumber, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        return await GetAsync(db, null, trackingNumber, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Records that an email mentions <paramref name="number"/>: adds the package if it's new, or, if this
    /// email is the newest about it, takes its status (when it says one), sender and subject.
    /// A package the person removed stays removed. Returns true if anything changed.
    /// </summary>
    public async Task<bool> RecordSightingAsync(FoundTrackingNumber number, PackageSighting sighting, DateTimeOffset now,
        CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);
        var existing = await GetAsync(db, tx, number.Number, ct).ConfigureAwait(false);

        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        if (existing is null)
        {
            cmd.CommandText = """
                INSERT INTO packages (tracking_number, carrier, sender, subject, status, updated_utc, added_utc, account_id, mail_message_id)
                VALUES ($n, $c, $s, $subj, $st, $u, $a, $acc, $m);
                """;
            cmd.Parameters.AddWithValue("$n", number.Number);
            cmd.Parameters.AddWithValue("$c", (int)number.Carrier);
            cmd.Parameters.AddWithValue("$a", now.ToUnixTimeMilliseconds());
        }
        else
        {
            if (sighting.Date < existing.UpdatedAt) return false; // an older email than the one already read
            var status = sighting.Status == PackageStatus.Unknown ? existing.Status : sighting.Status;
            if (existing.IsHidden || (existing.MailMessageId == sighting.MailMessageId && existing.Status == status)) return false;
            cmd.CommandText = """
                UPDATE packages SET sender = $s, subject = $subj, status = $st, updated_utc = $u, account_id = $acc,
                    mail_message_id = $m, carrier = CASE WHEN carrier = 0 THEN $c ELSE carrier END
                WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", existing.Id);
            cmd.Parameters.AddWithValue("$c", (int)number.Carrier);
            sighting = sighting with { Status = status };
        }
        cmd.Parameters.AddWithValue("$s", (object?)sighting.Sender ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$subj", (object?)sighting.Subject ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$st", (int)sighting.Status);
        cmd.Parameters.AddWithValue("$u", sighting.Date.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$acc", (object?)sighting.AccountId?.ToString() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$m", (object?)sighting.MailMessageId ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Adds a number the person typed in, or brings back and renames one already known.</summary>
    public async Task<TrackedPackage> AddManualAsync(FoundTrackingNumber number, string? name, DateTimeOffset now, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO packages (tracking_number, carrier, name, status, updated_utc, added_utc, is_manual)
                VALUES ($n, $c, $name, 0, $now, $now, 1)
                ON CONFLICT(tracking_number) DO UPDATE SET is_hidden = 0, name = COALESCE($name, name);
                """;
            cmd.Parameters.AddWithValue("$n", number.Number);
            cmd.Parameters.AddWithValue("$c", (int)number.Carrier);
            cmd.Parameters.AddWithValue("$name", string.IsNullOrWhiteSpace(name) ? DBNull.Value : name.Trim());
            cmd.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        return (await GetAsync(db, null, number.Number, ct).ConfigureAwait(false))!;
    }

    /// <summary>Gives a package the person's own name; null or blank goes back to the sender's name.</summary>
    public Task RenameAsync(long id, string? name, CancellationToken ct = default) =>
        UpdateAsync(id, "name = $v", string.IsNullOrWhiteSpace(name) ? null : name.Trim(), ct);

    /// <summary>Marks a package delivered (or not) by hand.</summary>
    public Task SetStatusAsync(long id, PackageStatus status, CancellationToken ct = default) =>
        UpdateAsync(id, "status = $v", (int)status, ct);

    /// <summary>Takes a package off the list. Emails about it won't add it back; typing the number in will.</summary>
    public Task HideAsync(long id, CancellationToken ct = default) => UpdateAsync(id, "is_hidden = $v", 1, ct);

    private async Task UpdateAsync(long id, string set, object? value, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = $"UPDATE packages SET {set} WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$v", value ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    // -------------------------------------------------------- scanned emails

    /// <summary>Which of <paramref name="keys"/> have been searched already.</summary>
    public async Task<IReadOnlySet<string>> GetScannedAsync(IEnumerable<string> keys, CancellationToken ct = default)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        foreach (var chunk in keys.Distinct().Chunk(500))
        {
            await using var cmd = db.CreateCommand();
            cmd.CommandText = $"SELECT message_key FROM scanned_messages WHERE message_key IN ({string.Join(",", chunk.Select((_, i) => $"$k{i}"))});";
            for (var i = 0; i < chunk.Length; i++) cmd.Parameters.AddWithValue($"$k{i}", chunk[i]);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false)) result.Add(r.GetString(0));
        }
        return result;
    }

    public async Task MarkScannedAsync(IEnumerable<string> keys, DateTimeOffset now, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);
        foreach (var key in keys)
        {
            await using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR REPLACE INTO scanned_messages (message_key, scanned_utc) VALUES ($k, $t);";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$t", now.ToUnixTimeMilliseconds());
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Forgets emails searched before <paramref name="before"/> (they're past the look-back window anyway).</summary>
    public async Task ForgetScannedBeforeAsync(DateTimeOffset before, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM scanned_messages WHERE scanned_utc < $t;";
        cmd.Parameters.AddWithValue("$t", before.ToUnixTimeMilliseconds());
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- helpers

    private static async Task<TrackedPackage?> GetAsync(SqliteConnection db, SqliteTransaction? tx, string number, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT * FROM packages WHERE tracking_number = $n;";
        cmd.Parameters.AddWithValue("$n", number);
        return (await ReadAsync(cmd, ct).ConfigureAwait(false)).FirstOrDefault();
    }

    private static async Task<IReadOnlyList<TrackedPackage>> ReadAsync(SqliteCommand cmd, CancellationToken ct)
    {
        var list = new List<TrackedPackage>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new TrackedPackage
            {
                Id = r.GetInt64(r.GetOrdinal("id")),
                TrackingNumber = r.GetString(r.GetOrdinal("tracking_number")),
                Carrier = (Carrier)r.GetInt32(r.GetOrdinal("carrier")),
                Name = StringOrNull(r, "name"),
                Sender = StringOrNull(r, "sender"),
                Subject = StringOrNull(r, "subject"),
                Status = (PackageStatus)r.GetInt32(r.GetOrdinal("status")),
                UpdatedAt = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(r.GetOrdinal("updated_utc"))),
                AddedAt = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(r.GetOrdinal("added_utc"))),
                AccountId = StringOrNull(r, "account_id") is { } a && Guid.TryParse(a, out var g) ? g : null,
                MailMessageId = r.IsDBNull(r.GetOrdinal("mail_message_id")) ? null : r.GetInt64(r.GetOrdinal("mail_message_id")),
                IsManual = r.GetInt64(r.GetOrdinal("is_manual")) != 0,
                IsHidden = r.GetInt64(r.GetOrdinal("is_hidden")) != 0,
            });
        }
        return list;
    }

    private static string? StringOrNull(DbDataReader r, string column)
    {
        var i = r.GetOrdinal(column);
        return r.IsDBNull(i) ? null : r.GetString(i);
    }

    private static async Task Exec(SqliteConnection db, string sql, CancellationToken ct, SqliteTransaction? tx = null)
    {
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
