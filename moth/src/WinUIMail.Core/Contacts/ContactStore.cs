using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace WinUIMail.Core.Contacts;

/// <summary>
/// Local SQLite copy of each account's contacts plus the "On this PC" address book. It lives in its own file
/// (contacts.db, next to mail.db) so its schema can change without touching mail. Each call opens a pooled
/// connection, so one instance can be shared.
/// </summary>
public sealed class ContactStore
{
    // Ordered schema scripts; PRAGMA user_version records how many have run. Never edit a shipped one.
    private static readonly string[] Migrations =
    [
        """
        CREATE TABLE contacts (
            id           INTEGER PRIMARY KEY AUTOINCREMENT,
            account_id   TEXT NOT NULL,
            remote_id    TEXT,
            etag         TEXT,
            display_name TEXT NOT NULL DEFAULT '',
            given_name   TEXT,
            surname      TEXT,
            company      TEXT,
            job_title    TEXT,
            birthday     TEXT,
            notes        TEXT,
            emails       TEXT NOT NULL DEFAULT '[]',
            phones       TEXT NOT NULL DEFAULT '[]',
            addresses    TEXT NOT NULL DEFAULT '[]',
            UNIQUE (account_id, remote_id)
        );
        CREATE INDEX ix_contacts_account ON contacts(account_id);
        """,
        // Favorites are only on this PC, so writing a synced contact leaves this column alone.
        "ALTER TABLE contacts ADD COLUMN favorite INTEGER NOT NULL DEFAULT 0;",
    ];

    private readonly string _connectionString;

    public ContactStore(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString();
    }

    private Task<SqliteConnection> OpenAsync(CancellationToken ct) =>
        Storage.BackgroundConnection.OpenAsync(_connectionString, ct);

    /// <summary>Raised after anything in the store changed.</summary>
    public event EventHandler? Changed;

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
                $"Contacts database schema version {version} is newer than this app supports ({Migrations.Length}).");

        for (var i = version; i < Migrations.Length; i++)
        {
            await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);
            await Exec(db, Migrations[i], ct, tx).ConfigureAwait(false);
            await Exec(db, $"PRAGMA user_version = {i + 1};", ct, tx).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>Every contact, or one account's (<see cref="Contact.LocalBook"/> for On this PC).</summary>
    public async Task<IReadOnlyList<Contact>> GetContactsAsync(Guid? accountId = null, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = accountId is null
            ? "SELECT * FROM contacts;"
            : "SELECT * FROM contacts WHERE account_id = $a;";
        if (accountId is { } a) cmd.Parameters.AddWithValue("$a", a.ToString());
        var list = new List<Contact>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    public async Task<Contact?> GetContactAsync(long id, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT * FROM contacts WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Read(r) : null;
    }

    /// <summary>
    /// Makes an account's stored contacts match <paramref name="contacts"/> from the server: adds new ones,
    /// updates changed ones and deletes ones that are gone. Keeps each contact's local id.
    /// </summary>
    public async Task ReplaceAccountAsync(Guid accountId, IEnumerable<Contact> contacts, CancellationToken ct = default)
    {
        var list = contacts.Where(c => c.RemoteId is not null).GroupBy(c => c.RemoteId).Select(g => g.First()).ToList();
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);

        var existing = new Dictionary<string, long>(StringComparer.Ordinal);
        await using (var get = db.CreateCommand())
        {
            get.Transaction = tx;
            get.CommandText = "SELECT id, remote_id FROM contacts WHERE account_id = $a AND remote_id IS NOT NULL;";
            get.Parameters.AddWithValue("$a", accountId.ToString());
            await using var r = await get.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false)) existing[r.GetString(1)] = r.GetInt64(0);
        }

        foreach (var c in list)
        {
            var row = c with { AccountId = accountId, Id = existing.GetValueOrDefault(c.RemoteId!) };
            await WriteAsync(db, tx, row, ct).ConfigureAwait(false);
            existing.Remove(c.RemoteId!);
        }

        foreach (var goneId in existing.Values)
            await DeleteAsync(db, tx, goneId, ct).ConfigureAwait(false);

        await tx.CommitAsync(ct).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Adds (Id 0) or changes a contact and returns it with its id.</summary>
    public async Task<Contact> SaveAsync(Contact contact, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);
        var id = await WriteAsync(db, tx, contact, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
        return contact with { Id = id };
    }

    /// <summary>Makes contacts favorites, or not. Syncing and editing keep this.</summary>
    public async Task SetFavoriteAsync(IEnumerable<long> ids, bool favorite, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);
        foreach (var id in ids)
        {
            await using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE contacts SET favorite = $f WHERE id = $id;";
            cmd.Parameters.AddWithValue("$f", favorite ? 1 : 0);
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);
        await DeleteAsync(db, tx, id, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Forgets an account's contacts (the account was removed from Moth). Nothing changes online.</summary>
    public async Task RemoveAccountAsync(Guid accountId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM contacts WHERE account_id = $a;";
        cmd.Parameters.AddWithValue("$a", accountId.ToString());
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The accounts that have contacts stored (not counting On this PC).</summary>
    public async Task<IReadOnlyList<Guid>> GetAccountIdsAsync(CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT account_id FROM contacts;";
        var list = new List<Guid>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            var id = Guid.Parse(r.GetString(0));
            if (id != Contact.LocalBook) list.Add(id);
        }
        return list;
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<long> WriteAsync(SqliteConnection db, SqliteTransaction tx, Contact c, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = c.Id == 0
            ? """
              INSERT INTO contacts (account_id, remote_id, etag, display_name, given_name, surname, company, job_title,
                                    birthday, notes, emails, phones, addresses)
              VALUES ($a, $r, $e, $dn, $gn, $sn, $co, $jt, $b, $n, $em, $ph, $ad)
              RETURNING id;
              """
            : """
              UPDATE contacts SET account_id = $a, remote_id = $r, etag = $e, display_name = $dn, given_name = $gn,
                  surname = $sn, company = $co, job_title = $jt, birthday = $b, notes = $n, emails = $em, phones = $ph,
                  addresses = $ad
              WHERE id = $id
              RETURNING id;
              """;
        cmd.Parameters.AddWithValue("$id", c.Id);
        cmd.Parameters.AddWithValue("$a", c.AccountId.ToString());
        cmd.Parameters.AddWithValue("$r", (object?)c.RemoteId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$e", (object?)c.ETag ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$dn", c.DisplayName);
        cmd.Parameters.AddWithValue("$gn", (object?)c.GivenName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$sn", (object?)c.Surname ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$co", (object?)c.Company ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$jt", (object?)c.JobTitle ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$b", c.Birthday is { } b ? b.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : DBNull.Value);
        cmd.Parameters.AddWithValue("$n", (object?)c.Notes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$em", JsonSerializer.Serialize(c.Emails));
        cmd.Parameters.AddWithValue("$ph", JsonSerializer.Serialize(c.Phones));
        cmd.Parameters.AddWithValue("$ad", JsonSerializer.Serialize(c.Addresses));
        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is null ? throw new InvalidOperationException("That contact isn't there any more.") : Convert.ToInt64(result);
    }

    private static async Task DeleteAsync(SqliteConnection db, SqliteTransaction tx, long id, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM contacts WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static Contact Read(DbDataReader r)
    {
        string? S(string name) => r[name] is string s ? s : null;
        static IReadOnlyList<LabeledValue> L(string? json) =>
            string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<List<LabeledValue>>(json) ?? [];
        return new Contact
        {
            Id = Convert.ToInt64(r["id"]),
            AccountId = Guid.Parse((string)r["account_id"]),
            RemoteId = S("remote_id"),
            ETag = S("etag"),
            DisplayName = S("display_name") ?? "",
            GivenName = S("given_name"),
            Surname = S("surname"),
            Company = S("company"),
            JobTitle = S("job_title"),
            Birthday = S("birthday") is { } b && DateOnly.TryParseExact(b, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null,
            Notes = S("notes"),
            Emails = L(S("emails")),
            Phones = L(S("phones")),
            Addresses = L(S("addresses")),
            IsFavorite = Convert.ToInt64(r["favorite"]) != 0,
        };
    }

    private static async Task Exec(SqliteConnection db, string sql, CancellationToken ct, SqliteTransaction? tx = null)
    {
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
