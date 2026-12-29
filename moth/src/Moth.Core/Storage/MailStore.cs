using System.Data.Common;
using Microsoft.Data.Sqlite;
using Moth.Core.Accounts;
using Moth.Core.Model;
using Moth.Core.Sending;

namespace Moth.Core.Storage;

/// <summary>
/// Local SQLite cache of accounts, folders, message summaries and downloaded bodies.
/// Each call opens a pooled connection, so one instance is safe to share across threads.
/// </summary>
public sealed partial class MailStore
{
    private readonly string _connectionString;

    public MailStore(string databasePath)
    {
        _connectionString = SqliteDatabase.ConnectionString(databasePath, foreignKeys: true);
    }

    private Task<SqliteConnection> OpenAsync(CancellationToken ct) =>
        SqliteDatabase.OpenAsync(_connectionString, ct);

    /// <summary>Creates or upgrades the schema. Call once at startup.</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await SqliteDatabase.UpgradeAsync(db, SchemaMigrations.Scripts, "Mail", ct).ConfigureAwait(false);
    }

    /// <summary>Current schema version (PRAGMA user_version).</summary>
    public async Task<int> GetSchemaVersionAsync(CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        return await SqliteDatabase.GetVersionAsync(db, ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- accounts

    public async Task SaveAccountAsync(MailAccount account, CancellationToken ct = default)
    {
        account.Validate();
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO accounts (id, display_name, email, user_name,
                imap_host, imap_port, imap_security, smtp_host, smtp_port, smtp_security, created_utc, auth_method)
            VALUES ($id, $name, $email, $user, $ih, $ip, $is, $sh, $sp, $ss, $created, $auth)
            ON CONFLICT(id) DO UPDATE SET
                display_name = excluded.display_name, email = excluded.email, user_name = excluded.user_name,
                imap_host = excluded.imap_host, imap_port = excluded.imap_port, imap_security = excluded.imap_security,
                smtp_host = excluded.smtp_host, smtp_port = excluded.smtp_port, smtp_security = excluded.smtp_security,
                auth_method = excluded.auth_method;
            """;
        cmd.Parameters.AddWithValue("$id", account.Id.ToString());
        cmd.Parameters.AddWithValue("$name", account.DisplayName);
        cmd.Parameters.AddWithValue("$email", account.EmailAddress);
        cmd.Parameters.AddWithValue("$user", account.UserName);
        cmd.Parameters.AddWithValue("$ih", account.Imap.Host);
        cmd.Parameters.AddWithValue("$ip", account.Imap.Port);
        cmd.Parameters.AddWithValue("$is", (int)account.Imap.Security);
        cmd.Parameters.AddWithValue("$sh", account.Smtp.Host);
        cmd.Parameters.AddWithValue("$sp", account.Smtp.Port);
        cmd.Parameters.AddWithValue("$ss", (int)account.Smtp.Security);
        cmd.Parameters.AddWithValue("$created", account.CreatedUtc.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$auth", (int)account.Auth);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<MailAccount>> GetAccountsAsync(CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT * FROM accounts ORDER BY created_utc, email;";
        var list = new List<MailAccount>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(ReadAccount(r));
        return list;
    }

    public async Task<MailAccount?> GetAccountAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT * FROM accounts WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadAccount(r) : null;
    }

    /// <summary>Deletes the account and, by cascade, its folders, messages and bodies.</summary>
    public async Task DeleteAccountAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM accounts WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static MailAccount ReadAccount(DbDataReader r) => new()
    {
        Id = Guid.Parse(r.GetString(r.GetOrdinal("id"))),
        DisplayName = r.GetString(r.GetOrdinal("display_name")),
        EmailAddress = r.GetString(r.GetOrdinal("email")),
        UserName = r.GetString(r.GetOrdinal("user_name")),
        Imap = new ServerEndpoint(r.GetString(r.GetOrdinal("imap_host")), r.GetInt32(r.GetOrdinal("imap_port")),
            (ConnectionSecurity)r.GetInt32(r.GetOrdinal("imap_security"))),
        Smtp = new ServerEndpoint(r.GetString(r.GetOrdinal("smtp_host")), r.GetInt32(r.GetOrdinal("smtp_port")),
            (ConnectionSecurity)r.GetInt32(r.GetOrdinal("smtp_security"))),
        CreatedUtc = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(r.GetOrdinal("created_utc"))),
        Auth = (AuthMethod)r.GetInt32(r.GetOrdinal("auth_method")),
    };

    // ----------------------------------------------------------------- folders

    /// <summary>
    /// Makes the local folder list match <paramref name="remoteFolders"/>: inserts new folders,
    /// updates names and roles, and deletes folders (with their messages) that no longer exist.
    /// Keeps the sync state of folders that remain.
    /// </summary>
    public async Task<IReadOnlyList<MailFolder>> ReplaceFoldersAsync(Guid accountId,
        IReadOnlyCollection<MailFolder> remoteFolders, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using (var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            foreach (var f in remoteFolders)
            {
                await using var up = db.CreateCommand();
                up.Transaction = tx;
                up.CommandText = """
                    INSERT INTO folders (account_id, full_name, display_name, role, delimiter, can_select)
                    VALUES ($a, $full, $name, $role, $delim, $sel)
                    ON CONFLICT(account_id, full_name) DO UPDATE SET
                        display_name = excluded.display_name, role = excluded.role,
                        delimiter = excluded.delimiter, can_select = excluded.can_select;
                    """;
                up.Parameters.AddWithValue("$a", accountId.ToString());
                up.Parameters.AddWithValue("$full", f.FullName);
                up.Parameters.AddWithValue("$name", f.DisplayName);
                up.Parameters.AddWithValue("$role", (int)f.Role);
                up.Parameters.AddWithValue("$delim", f.Delimiter is { } d ? d.ToString() : DBNull.Value);
                up.Parameters.AddWithValue("$sel", f.CanSelect ? 1 : 0);
                await up.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await using var existing = db.CreateCommand();
            existing.Transaction = tx;
            existing.CommandText = "SELECT id, full_name FROM folders WHERE account_id = $a;";
            existing.Parameters.AddWithValue("$a", accountId.ToString());
            var keep = new HashSet<string>(remoteFolders.Select(f => f.FullName), StringComparer.Ordinal);
            var stale = new List<long>();
            await using (var r = await existing.ExecuteReaderAsync(ct).ConfigureAwait(false))
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                    if (!keep.Contains(r.GetString(1))) stale.Add(r.GetInt64(0));

            foreach (var id in stale)
            {
                await using var del = db.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM folders WHERE id = $id;";
                del.Parameters.AddWithValue("$id", id);
                await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        return await GetFoldersAsync(db, accountId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// After a folder moved on the server: renames it and every folder inside it, keeping their
    /// cached mail (servers keep UIDs when a folder is renamed).
    /// </summary>
    public async Task RenameFolderTreeAsync(Guid accountId, string oldFullName, string newFullName, char delimiter,
        CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);
        var renames = new List<(long Id, string Name)>();
        await using (var sel = db.CreateCommand())
        {
            sel.Transaction = tx;
            sel.CommandText = "SELECT id, full_name FROM folders WHERE account_id = $a;";
            sel.Parameters.AddWithValue("$a", accountId.ToString());
            await using var r = await sel.ExecuteReaderAsync(ct).ConfigureAwait(false);
            var prefix = oldFullName + delimiter;
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var name = r.GetString(1);
                if (name == oldFullName) renames.Add((r.GetInt64(0), newFullName));
                else if (name.StartsWith(prefix, StringComparison.Ordinal))
                    renames.Add((r.GetInt64(0), newFullName + name[oldFullName.Length..]));
            }
        }

        // Rows already holding a target name (left from an earlier listing) would break the unique index.
        foreach (var (_, name) in renames)
        {
            await using var del = db.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM folders WHERE account_id = $a AND full_name = $n;";
            del.Parameters.AddWithValue("$a", accountId.ToString());
            del.Parameters.AddWithValue("$n", name);
            await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        foreach (var (id, name) in renames)
        {
            await using var up = db.CreateCommand();
            up.Transaction = tx;
            up.CommandText = "UPDATE folders SET full_name = $n WHERE id = $id;";
            up.Parameters.AddWithValue("$n", name);
            up.Parameters.AddWithValue("$id", id);
            await up.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<MailFolder>> GetFoldersAsync(Guid accountId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        return await GetFoldersAsync(db, accountId, ct).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<MailFolder>> GetFoldersAsync(SqliteConnection db, Guid accountId, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand();
        // Inbox first, then the other special folders, then everything else by name.
        cmd.CommandText = """
            SELECT * FROM folders WHERE account_id = $a
            ORDER BY CASE role WHEN 0 THEN 100 ELSE role END, full_name COLLATE NOCASE;
            """;
        cmd.Parameters.AddWithValue("$a", accountId.ToString());
        var list = new List<MailFolder>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(ReadFolder(r));
        return list;
    }

    public async Task<MailFolder?> GetFolderAsync(long folderId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT * FROM folders WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", folderId);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadFolder(r) : null;
    }

    public async Task SetFolderSyncStateAsync(long folderId, uint uidValidity, DateTimeOffset syncedUtc, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE folders SET uid_validity = $v, last_synced_utc = $t WHERE id = $id;";
        cmd.Parameters.AddWithValue("$v", (long)uidValidity);
        cmd.Parameters.AddWithValue("$t", syncedUtc.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$id", folderId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Remembers what the server said about a folder, for the next sync to compare with.</summary>
    public async Task SetFolderRemoteStateAsync(long folderId, string? state, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE folders SET remote_state = $s WHERE id = $id;";
        cmd.Parameters.AddWithValue("$s", (object?)state ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", folderId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static MailFolder ReadFolder(DbDataReader r)
    {
        var stateOrd = r.GetOrdinal("remote_state");
        var delimOrd = r.GetOrdinal("delimiter");
        var uvOrd = r.GetOrdinal("uid_validity");
        var syncOrd = r.GetOrdinal("last_synced_utc");
        return new MailFolder
        {
            Id = r.GetInt64(r.GetOrdinal("id")),
            AccountId = Guid.Parse(r.GetString(r.GetOrdinal("account_id"))),
            FullName = r.GetString(r.GetOrdinal("full_name")),
            DisplayName = r.GetString(r.GetOrdinal("display_name")),
            Role = (FolderRole)r.GetInt32(r.GetOrdinal("role")),
            Delimiter = r.IsDBNull(delimOrd) ? null : r.GetString(delimOrd)[0],
            CanSelect = r.GetInt32(r.GetOrdinal("can_select")) != 0,
            UidValidity = r.IsDBNull(uvOrd) ? null : (uint)r.GetInt64(uvOrd),
            LastSyncedUtc = r.IsDBNull(syncOrd) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(syncOrd)),
            RemoteState = r.IsDBNull(stateOrd) ? null : r.GetString(stateOrd),
        };
    }

    // ---------------------------------------------------------------- messages

    /// <summary>Inserts or updates summaries by (folder, UID). Keeps any downloaded preview and body.</summary>
    public async Task UpsertMessagesAsync(long folderId, IEnumerable<MessageSummary> messages, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO messages (folder_id, uid, message_id, subject, from_name, from_address,
                to_list, cc_list, date_utc, flags, size, has_attachments, in_reply_to, refs)
            VALUES ($f, $uid, $mid, $subj, $fn, $fa, $to, $cc, $date, $flags, $size, $att, $irt, $refs)
            ON CONFLICT(folder_id, uid) DO UPDATE SET
                message_id = excluded.message_id, subject = excluded.subject,
                from_name = excluded.from_name, from_address = excluded.from_address,
                to_list = excluded.to_list, cc_list = excluded.cc_list, date_utc = excluded.date_utc,
                flags = excluded.flags, size = excluded.size,
                has_attachments = MAX(messages.has_attachments, excluded.has_attachments),
                in_reply_to = COALESCE(excluded.in_reply_to, messages.in_reply_to),
                refs = CASE WHEN excluded.refs = '' THEN messages.refs ELSE excluded.refs END;
            """;
        var p = new
        {
            f = cmd.Parameters.Add("$f", SqliteType.Integer),
            uid = cmd.Parameters.Add("$uid", SqliteType.Integer),
            mid = cmd.Parameters.Add("$mid", SqliteType.Text),
            subj = cmd.Parameters.Add("$subj", SqliteType.Text),
            fn = cmd.Parameters.Add("$fn", SqliteType.Text),
            fa = cmd.Parameters.Add("$fa", SqliteType.Text),
            to = cmd.Parameters.Add("$to", SqliteType.Text),
            cc = cmd.Parameters.Add("$cc", SqliteType.Text),
            date = cmd.Parameters.Add("$date", SqliteType.Integer),
            flags = cmd.Parameters.Add("$flags", SqliteType.Integer),
            size = cmd.Parameters.Add("$size", SqliteType.Integer),
            att = cmd.Parameters.Add("$att", SqliteType.Integer),
            irt = cmd.Parameters.Add("$irt", SqliteType.Text),
            refs = cmd.Parameters.Add("$refs", SqliteType.Text),
        };
        foreach (var m in messages)
        {
            p.f.Value = folderId;
            p.uid.Value = (long)m.Uid;
            p.mid.Value = (object?)m.MessageId ?? DBNull.Value;
            p.subj.Value = m.Subject;
            p.fn.Value = (object?)m.From?.Name ?? DBNull.Value;
            p.fa.Value = (object?)m.From?.Address ?? DBNull.Value;
            p.to.Value = AddressCodec.Encode(m.To);
            p.cc.Value = AddressCodec.Encode(m.Cc);
            p.date.Value = m.Date.ToUnixTimeMilliseconds();
            p.flags.Value = (int)m.Flags;
            p.size.Value = m.Size;
            p.att.Value = m.HasAttachments ? 1 : 0;
            p.irt.Value = (object?)m.InReplyTo ?? DBNull.Value;
            p.refs.Value = Mail.MessageIds.Join(m.References);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Messages in a folder that pass <paramref name="filter"/>, newest first.</summary>
    public async Task<IReadOnlyList<MessageSummary>> GetMessagesAsync(long folderId, int offset = 0, int limit = 100,
        CancellationToken ct = default, MessageFilter filter = MessageFilter.All)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = $"""
            SELECT * FROM messages WHERE folder_id = $f AND {filter.Sql("flags") ?? "1"}
            ORDER BY date_utc DESC, uid DESC LIMIT $limit OFFSET $offset;
            """;
        cmd.Parameters.AddWithValue("$f", folderId);
        cmd.Parameters.AddWithValue("$limit", limit);
        cmd.Parameters.AddWithValue("$offset", offset);
        return await ReadMessagesAsync(cmd, ct).ConfigureAwait(false);
    }

    public async Task<MessageSummary?> GetMessageAsync(long messageId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT * FROM messages WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", messageId);
        var list = await ReadMessagesAsync(cmd, ct).ConfigureAwait(false);
        return list.Count == 0 ? null : list[0];
    }

    /// <summary>
    /// Searches the cached mail, newest first. Every word must appear somewhere in the subject,
    /// sender, recipients, preview or downloaded text; search words such as from: and is:unread work too
    /// (<see cref="Search.MailSearch"/>). <paramref name="accountId"/> null searches
    /// every account. Only what has been downloaded can be found.
    /// </summary>
    public async Task<IReadOnlyList<MessageSummary>> SearchAsync(Guid? accountId, string text, int limit = 100,
        CancellationToken ct = default, MessageFilter filter = MessageFilter.All)
    {
        var search = Search.MailSearch.Parse(text);
        if (search.IsEmpty) return [];

        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        var where = new List<string>();
        if (accountId is { } a)
        {
            where.Add("f.account_id = $a");
            cmd.Parameters.AddWithValue("$a", a.ToString());
        }

        if (filter.Sql("m.flags") is { } filterSql) where.Add(filterSql);
        AddWords(cmd, where, [.. search.Words]);
        AddParts(cmd, where, search);
        cmd.CommandText = $"""
            SELECT m.* FROM messages m
            JOIN folders f ON f.id = m.folder_id
            LEFT JOIN message_bodies b ON b.message_id = m.id
            WHERE {string.Join(" AND ", where)}
            ORDER BY m.date_utc DESC LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);
        return await ReadMessagesAsync(cmd, ct).ConfigureAwait(false);
    }

    /// <summary>Adds a condition per word: it must be in the subject, sender, recipients, preview or downloaded text.</summary>
    private static void AddWords(SqliteCommand cmd, List<string> where, string[] words)
    {
        for (var i = 0; i < words.Length; i++)
        {
            var q = $"$q{i}";
            where.Add($"""
                (m.subject LIKE {q} ESCAPE '\' OR m.from_name LIKE {q} ESCAPE '\'
                 OR m.from_address LIKE {q} ESCAPE '\' OR m.to_list LIKE {q} ESCAPE '\'
                 OR m.cc_list LIKE {q} ESCAPE '\' OR m.preview LIKE {q} ESCAPE '\'
                 OR b.text_body LIKE {q} ESCAPE '\')
                """);
            cmd.Parameters.AddWithValue(q, Contains(words[i]));
        }
    }

    /// <summary>A LIKE pattern for "contains this text", with LIKE's own characters taken literally.</summary>
    private static string Contains(string text) =>
        $"%{text.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_")}%";

    /// <summary>Adds the conditions of from:, to:, subject:, has:, is: and the dates.</summary>
    private static void AddParts(SqliteCommand cmd, List<string> where, Search.MailSearch search)
    {
        void AddText(string name, IReadOnlyList<string> values, params string[] columns)
        {
            for (var i = 0; i < values.Count; i++)
            {
                var p = $"${name}{i}";
                where.Add("(" + string.Join(" OR ", columns.Select(c => $@"m.{c} LIKE {p} ESCAPE '\'")) + ")");
                cmd.Parameters.AddWithValue(p, Contains(values[i]));
            }
        }

        AddText("from", search.From, "from_name", "from_address");
        AddText("to", search.To, "to_list", "cc_list");
        AddText("subject", search.Subject, "subject");
        if (search.HasAttachment) where.Add("m.has_attachments <> 0");
        if (search.IsRead is { } read) where.Add($"(m.flags & {(int)MessageFlags.Seen}) {(read ? "<>" : "=")} 0");
        if (search.IsFlagged is { } flagged) where.Add($"(m.flags & {(int)MessageFlags.Flagged}) {(flagged ? "<>" : "=")} 0");
        if (search.Before is { } before)
        {
            where.Add("m.date_utc < $before");
            cmd.Parameters.AddWithValue("$before", Search.MailSearch.StartOf(before).ToUnixTimeMilliseconds());
        }

        if (search.After is { } after)
        {
            where.Add("m.date_utc >= $after");
            cmd.Parameters.AddWithValue("$after", Search.MailSearch.StartOf(after).ToUnixTimeMilliseconds());
        }
    }

    /// <summary>
    /// Downloaded mail of the given accounts, newest first, never from Trash or Junk. A message in several folders
    /// (Gmail labels) comes once. Used for connected agents.
    /// </summary>
    public async Task<IReadOnlyList<(Guid AccountId, MessageSummary Message)>> FindMailAsync(IReadOnlyCollection<Guid> accounts, string text,
        bool unreadOnly, DateTimeOffset? since, int limit, CancellationToken ct = default)
    {
        var accountOf = new Dictionary<long, Guid>();
        foreach (var account in accounts)
        {
            foreach (var folder in await GetFoldersAsync(account, ct).ConfigureAwait(false))
                if (folder.Role is not (FolderRole.Trash or FolderRole.Junk)) accountOf[folder.Id] = account;
        }
        if (accountOf.Count == 0) return [];

        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        var where = new List<string> { $"m.folder_id IN ({string.Join(',', accountOf.Keys)})" };
        if (unreadOnly) where.Add("(m.flags & 1) = 0");
        if (since is { } from)
        {
            where.Add("m.date_utc >= $since");
            cmd.Parameters.AddWithValue("$since", from.ToUnixTimeMilliseconds());
        }
        AddWords(cmd, where, text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        cmd.CommandText = $"""
            SELECT m.* FROM messages m
            LEFT JOIN message_bodies b ON b.message_id = m.id
            WHERE {string.Join(" AND ", where)}
            ORDER BY m.date_utc DESC LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit * 3); // room for the copies left out below
        var seen = new HashSet<(Guid, string)>();
        return (await ReadMessagesAsync(cmd, ct).ConfigureAwait(false))
            .Select(m => (AccountId: accountOf[m.FolderId], Message: m))
            .Where(m => m.Message.MessageId is null || seen.Add((m.AccountId, m.Message.MessageId)))
            .Take(limit).ToList();
    }

    /// <summary>UID → flags for everything cached in a folder.</summary>
    public async Task<IReadOnlyDictionary<uint, MessageFlags>> GetUidFlagsAsync(long folderId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT uid, flags FROM messages WHERE folder_id = $f;";
        cmd.Parameters.AddWithValue("$f", folderId);
        var map = new Dictionary<uint, MessageFlags>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            map[(uint)r.GetInt64(0)] = (MessageFlags)r.GetInt32(1);
        return map;
    }

    public async Task<int> GetUnreadCountAsync(long folderId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM messages WHERE folder_id = $f AND (flags & $seen) = 0;";
        cmd.Parameters.AddWithValue("$f", folderId);
        cmd.Parameters.AddWithValue("$seen", (int)MessageFlags.Seen);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }

    /// <summary>Unread messages per folder of an account, in one query. Folders without unread mail are left out.</summary>
    public async Task<IReadOnlyDictionary<long, int>> GetUnreadCountsAsync(Guid accountId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT m.folder_id, COUNT(*) FROM folders f JOIN messages m ON m.folder_id = f.id
            WHERE f.account_id = $a AND (m.flags & $seen) = 0 GROUP BY m.folder_id;
            """;
        cmd.Parameters.AddWithValue("$a", accountId.ToString());
        cmd.Parameters.AddWithValue("$seen", (int)MessageFlags.Seen);
        var counts = new Dictionary<long, int>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) counts[r.GetInt64(0)] = r.GetInt32(1);
        return counts;
    }

    public async Task UpdateFlagsAsync(long folderId, IReadOnlyDictionary<uint, MessageFlags> flagsByUid, CancellationToken ct = default)
    {
        if (flagsByUid.Count == 0) return;
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE messages SET flags = $flags WHERE folder_id = $f AND uid = $uid;";
        var pf = cmd.Parameters.Add("$flags", SqliteType.Integer);
        cmd.Parameters.AddWithValue("$f", folderId);
        var pu = cmd.Parameters.Add("$uid", SqliteType.Integer);
        foreach (var (uid, flags) in flagsByUid)
        {
            pf.Value = (int)flags;
            pu.Value = (long)uid;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Turns one flag on or off, leaving the messages' other flags as they are.</summary>
    public async Task ChangeFlagAsync(long folderId, IEnumerable<uint> uids, MessageFlags flag, bool on, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"UPDATE messages SET flags = {(on ? "flags | $flag" : "flags & ~$flag")} WHERE folder_id = $f AND uid = $uid;";
        cmd.Parameters.AddWithValue("$flag", (int)flag);
        cmd.Parameters.AddWithValue("$f", folderId);
        var pu = cmd.Parameters.Add("$uid", SqliteType.Integer);
        foreach (var uid in uids)
        {
            pu.Value = (long)uid;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteMessagesAsync(long folderId, IEnumerable<uint> uids, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM messages WHERE folder_id = $f AND uid = $uid;";
        cmd.Parameters.AddWithValue("$f", folderId);
        var pu = cmd.Parameters.Add("$uid", SqliteType.Integer);
        foreach (var uid in uids)
        {
            pu.Value = (long)uid;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Drops every cached message in a folder (used when UIDVALIDITY changes).</summary>
    public async Task ClearFolderAsync(long folderId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM messages WHERE folder_id = $f; UPDATE folders SET uid_validity = NULL WHERE id = $f;";
        cmd.Parameters.AddWithValue("$f", folderId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ bodies

    public async Task SaveBodyAsync(MessageBody body, string? preview, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var cmd = db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO message_bodies (message_id, text_body, html_body, unsubscribe, invite) VALUES ($id, $t, $h, $u, $inv)
                ON CONFLICT(message_id) DO UPDATE SET text_body = excluded.text_body, html_body = excluded.html_body,
                    unsubscribe = excluded.unsubscribe, invite = excluded.invite;
                DELETE FROM attachments WHERE message_id = $id;
                UPDATE messages SET preview = $preview, has_attachments = $att WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", body.MessageId);
            cmd.Parameters.AddWithValue("$t", (object?)body.TextBody ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$h", (object?)body.HtmlBody ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$preview", (object?)preview ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$u", (object?)body.Unsubscribe?.Encode() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$inv", (object?)body.InviteIcs ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$att", body.Attachments.Count > 0 ? 1 : 0);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        foreach (var a in body.Attachments)
        {
            await using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO attachments (message_id, file_name, content_type, size) VALUES ($id, $n, $c, $s);";
            cmd.Parameters.AddWithValue("$id", body.MessageId);
            cmd.Parameters.AddWithValue("$n", a.FileName);
            cmd.Parameters.AddWithValue("$c", a.ContentType);
            cmd.Parameters.AddWithValue("$s", a.Size);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Of the folder's <paramref name="newest"/> messages, those up to <paramref name="maxSize"/> bytes whose text isn't here yet, newest first.</summary>
    public async Task<IReadOnlyList<long>> GetIdsWithoutBodyAsync(long folderId, int newest, long maxSize, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT id FROM (SELECT id, size, date_utc, uid FROM messages WHERE folder_id = $f ORDER BY date_utc DESC, uid DESC LIMIT $n)
            WHERE size <= $max AND NOT EXISTS (SELECT 1 FROM message_bodies WHERE message_id = id)
            ORDER BY date_utc DESC, uid DESC;
            """;
        cmd.Parameters.AddWithValue("$f", folderId);
        cmd.Parameters.AddWithValue("$n", newest);
        cmd.Parameters.AddWithValue("$max", maxSize);
        var ids = new List<long>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) ids.Add(r.GetInt64(0));
        return ids;
    }

    public async Task<MessageBody?> GetBodyAsync(long messageId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        string? text, html, unsubscribe, invite;
        await using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT text_body, html_body, unsubscribe, invite FROM message_bodies WHERE message_id = $id;";
            cmd.Parameters.AddWithValue("$id", messageId);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
            text = r.IsDBNull(0) ? null : r.GetString(0);
            html = r.IsDBNull(1) ? null : r.GetString(1);
            unsubscribe = r.IsDBNull(2) ? null : r.GetString(2);
            invite = r.IsDBNull(3) ? null : r.GetString(3);
        }

        var attachments = new List<AttachmentInfo>();
        await using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT file_name, content_type, size FROM attachments WHERE message_id = $id ORDER BY rowid;";
            cmd.Parameters.AddWithValue("$id", messageId);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                attachments.Add(new AttachmentInfo(r.GetString(0), r.GetString(1), r.GetInt64(2)));
        }
        return new MessageBody
        {
            MessageId = messageId, TextBody = text, HtmlBody = html, Attachments = attachments,
            Unsubscribe = Mail.UnsubscribeInfo.Decode(unsubscribe), InviteIcs = invite,
        };
    }

    // ----------------------------------------------------------------- helpers

    private static async Task<IReadOnlyList<MessageSummary>> ReadMessagesAsync(SqliteCommand cmd, CancellationToken ct)
    {
        var list = new List<MessageSummary>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            var fa = r.GetOrdinal("from_address");
            var fn = r.GetOrdinal("from_name");
            var mid = r.GetOrdinal("message_id");
            var pv = r.GetOrdinal("preview");
            var irt = r.GetOrdinal("in_reply_to");
            list.Add(new MessageSummary
            {
                Id = r.GetInt64(r.GetOrdinal("id")),
                FolderId = r.GetInt64(r.GetOrdinal("folder_id")),
                Uid = (uint)r.GetInt64(r.GetOrdinal("uid")),
                MessageId = r.IsDBNull(mid) ? null : r.GetString(mid),
                Subject = r.GetString(r.GetOrdinal("subject")),
                From = r.IsDBNull(fa) ? null : new EmailAddress(r.IsDBNull(fn) ? null : r.GetString(fn), r.GetString(fa)),
                To = AddressCodec.Decode(r.GetString(r.GetOrdinal("to_list"))),
                Cc = AddressCodec.Decode(r.GetString(r.GetOrdinal("cc_list"))),
                Date = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(r.GetOrdinal("date_utc"))),
                Flags = (MessageFlags)r.GetInt32(r.GetOrdinal("flags")),
                Size = r.GetInt64(r.GetOrdinal("size")),
                Preview = r.IsDBNull(pv) ? null : r.GetString(pv),
                HasAttachments = r.GetInt32(r.GetOrdinal("has_attachments")) != 0,
                InReplyTo = r.IsDBNull(irt) ? null : r.GetString(irt),
                References = Mail.MessageIds.Parse(r.GetString(r.GetOrdinal("refs"))),
            });
        }
        return list;
    }

    // ------------------------------------------------------------------ outbox

    public async Task<long> AddToOutboxAsync(OutboxItem item, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO outbox (account_id, mime, send_at_utc, kind, original_message_id, last_error, created_utc)
            VALUES ($account, $mime, $at, $kind, $original, NULL, $created);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$account", item.AccountId.ToString());
        cmd.Parameters.AddWithValue("$mime", item.Mime);
        cmd.Parameters.AddWithValue("$at", item.SendAtUtc.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$kind", (int)item.Kind);
        cmd.Parameters.AddWithValue("$original", (object?)item.OriginalMessageId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$created", item.CreatedUtc.ToUnixTimeMilliseconds());
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }

    /// <summary>Everything waiting in the Outbox, soonest first.</summary>
    public async Task<IReadOnlyList<OutboxItem>> GetOutboxAsync(CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT * FROM outbox ORDER BY send_at_utc, id;";
        var list = new List<OutboxItem>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new OutboxItem
            {
                Id = r.GetInt64(r.GetOrdinal("id")),
                AccountId = Guid.Parse(r.GetString(r.GetOrdinal("account_id"))),
                Mime = (byte[])r["mime"],
                SendAtUtc = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(r.GetOrdinal("send_at_utc"))),
                Kind = (Sending.ComposeKind)r.GetInt32(r.GetOrdinal("kind")),
                OriginalMessageId = r.IsDBNull(r.GetOrdinal("original_message_id")) ? null : r.GetInt64(r.GetOrdinal("original_message_id")),
                LastError = r.IsDBNull(r.GetOrdinal("last_error")) ? null : r.GetString(r.GetOrdinal("last_error")),
                CreatedUtc = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(r.GetOrdinal("created_utc"))),
            });
        }

        return list;
    }

    /// <summary>Takes an item out of the Outbox. False if it was already gone (sent, or cancelled).</summary>
    public async Task<bool> RemoveFromOutboxAsync(long id, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM outbox WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    public async Task SetOutboxErrorAsync(long id, string? error, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE outbox SET last_error = $error WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$error", (object?)error ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task SetOutboxSendAtAsync(long id, DateTimeOffset sendAtUtc, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE outbox SET send_at_utc = $at WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$at", sendAtUtc.ToUnixTimeMilliseconds());
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
