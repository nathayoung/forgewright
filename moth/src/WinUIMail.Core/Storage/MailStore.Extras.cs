using System.Data.Common;
using Microsoft.Data.Sqlite;
using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;

namespace WinUIMail.Core.Storage;

// Pin and snooze marks, rules, conversations, new-mail tracking and address suggestions.
public sealed partial class MailStore
{
    // ------------------------------------------------------------------- marks

    /// <summary>Every pin and snooze mark, of one account or (null) of all of them.</summary>
    public async Task<IReadOnlyList<MessageMark>> GetMarksAsync(Guid? accountId = null, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = accountId is null
            ? "SELECT * FROM message_marks;"
            : "SELECT * FROM message_marks WHERE account_id = $a;";
        if (accountId is { } a) cmd.Parameters.AddWithValue("$a", a.ToString());
        var list = new List<MessageMark>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(ReadMark(r));
        return list;
    }

    /// <summary>Saves a mark; one with nothing left on it (not pinned, not snoozed, never woken, pictures not allowed, no theme of its own) is removed.</summary>
    public async Task SaveMarkAsync(MessageMark mark, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        if (!mark.Pinned && mark.SnoozedUntilUtc is null && mark.WokeUtc is null && !mark.ShowImages && mark.Theme == MessageTheme.App)
        {
            cmd.CommandText = "DELETE FROM message_marks WHERE account_id = $a AND mark_key = $k;";
        }
        else
        {
            cmd.CommandText = """
                INSERT INTO message_marks (account_id, mark_key, pinned, snoozed_until_utc, woke_utc, show_images, theme)
                VALUES ($a, $k, $p, $s, $w, $i, $t)
                ON CONFLICT(account_id, mark_key) DO UPDATE SET
                    pinned = excluded.pinned, snoozed_until_utc = excluded.snoozed_until_utc, woke_utc = excluded.woke_utc,
                    show_images = excluded.show_images, theme = excluded.theme;
                """;
            cmd.Parameters.AddWithValue("$p", mark.Pinned ? 1 : 0);
            cmd.Parameters.AddWithValue("$i", mark.ShowImages ? 1 : 0);
            cmd.Parameters.AddWithValue("$t", (int)mark.Theme);
            cmd.Parameters.AddWithValue("$s", (object?)mark.SnoozedUntilUtc?.ToUnixTimeMilliseconds() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$w", (object?)mark.WokeUtc?.ToUnixTimeMilliseconds() ?? DBNull.Value);
        }

        cmd.Parameters.AddWithValue("$a", mark.AccountId.ToString());
        cmd.Parameters.AddWithValue("$k", mark.Key);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static MessageMark ReadMark(DbDataReader r)
    {
        var s = r.GetOrdinal("snoozed_until_utc");
        var w = r.GetOrdinal("woke_utc");
        return new MessageMark
        {
            AccountId = Guid.Parse(r.GetString(r.GetOrdinal("account_id"))),
            Key = r.GetString(r.GetOrdinal("mark_key")),
            Pinned = r.GetInt32(r.GetOrdinal("pinned")) != 0,
            ShowImages = r.GetInt32(r.GetOrdinal("show_images")) != 0,
            Theme = (MessageTheme)r.GetInt32(r.GetOrdinal("theme")),
            SnoozedUntilUtc = r.IsDBNull(s) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(s)),
            WokeUtc = r.IsDBNull(w) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(w)),
        };
    }

    /// <summary>The cached copies of a marked message in its account (Gmail keeps one in each label's folder).</summary>
    public async Task<IReadOnlyList<MessageSummary>> FindByMarkKeyAsync(Guid accountId, string key, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        if (key.StartsWith('#') && key[1..].Split(':') is [var f, var u] && long.TryParse(f, out var folderId) && long.TryParse(u, out var uid))
        {
            cmd.CommandText = "SELECT m.* FROM messages m WHERE m.folder_id = $f AND m.uid = $u;";
            cmd.Parameters.AddWithValue("$f", folderId);
            cmd.Parameters.AddWithValue("$u", uid);
        }
        else
        {
            cmd.CommandText = """
                SELECT m.* FROM messages m JOIN folders f ON f.id = m.folder_id
                WHERE f.account_id = $a AND m.message_id = $k ORDER BY f.role = 7, f.role;
                """;
            cmd.Parameters.AddWithValue("$a", accountId.ToString());
            cmd.Parameters.AddWithValue("$k", key);
        }

        return await ReadMessagesAsync(cmd, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ conversations

    /// <summary>
    /// Messages of the account, in any folder but Trash and Junk, that share a Message-ID with <paramref name="ids"/>:
    /// the messages themselves, those they refer to, and those that refer to them.
    /// </summary>
    public async Task<IReadOnlyList<MessageSummary>> GetRelatedMessagesAsync(Guid accountId, IEnumerable<string> ids,
        CancellationToken ct = default)
    {
        var list = ids.Where(i => i.Length > 0).Distinct(StringComparer.Ordinal).Take(60).ToList();
        if (list.Count == 0) return [];
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        var clauses = new List<string>();
        for (var i = 0; i < list.Count; i++)
        {
            clauses.Add($"m.message_id = $i{i} OR m.in_reply_to = $i{i} OR m.refs LIKE $l{i} ESCAPE '\\'");
            cmd.Parameters.AddWithValue($"$i{i}", list[i]);
            var escaped = list[i].Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
            cmd.Parameters.AddWithValue($"$l{i}", $"%<{escaped}>%");
        }

        cmd.CommandText = $"""
            SELECT m.* FROM messages m JOIN folders f ON f.id = m.folder_id
            WHERE f.account_id = $a AND f.role NOT IN (4, 5) AND ({string.Join(" OR ", clauses)})
            ORDER BY m.date_utc DESC LIMIT 200;
            """;
        cmd.Parameters.AddWithValue("$a", accountId.ToString());
        return await ReadMessagesAsync(cmd, ct).ConfigureAwait(false);
    }

    // --------------------------------------------------------- new-mail tracking

    /// <summary>The highest UID in the folder already handed to rules and new-mail alerts; null before the first time.</summary>
    public async Task<uint?> GetNewMailMarkAsync(long folderId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT new_mail_uid FROM folders WHERE id = $f;";
        cmd.Parameters.AddWithValue("$f", folderId);
        var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is null or DBNull ? null : (uint)Convert.ToInt64(value);
    }

    public async Task SetNewMailMarkAsync(long folderId, uint uid, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE folders SET new_mail_uid = $u WHERE id = $f;";
        cmd.Parameters.AddWithValue("$f", folderId);
        cmd.Parameters.AddWithValue("$u", (long)uid);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Messages in the folder with a UID above <paramref name="uid"/>, oldest first.</summary>
    public async Task<IReadOnlyList<MessageSummary>> GetMessagesAboveUidAsync(long folderId, uint uid, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT * FROM messages WHERE folder_id = $f AND uid > $u ORDER BY uid;";
        cmd.Parameters.AddWithValue("$f", folderId);
        cmd.Parameters.AddWithValue("$u", (long)uid);
        return await ReadMessagesAsync(cmd, ct).ConfigureAwait(false);
    }

    /// <summary>The highest cached UID of a folder, or null when it has no cached mail.</summary>
    public async Task<uint?> GetHighestUidAsync(long folderId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT MAX(uid) FROM messages WHERE folder_id = $f;";
        cmd.Parameters.AddWithValue("$f", folderId);
        var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is null or DBNull ? null : (uint)Convert.ToInt64(value);
    }

    // ------------------------------------------------------------------- rules

    public async Task<IReadOnlyList<MailRule>> GetRulesAsync(CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT * FROM rules ORDER BY sort_order, id;";
        var list = new List<MailRule>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            string? Text(string column) => r.IsDBNull(r.GetOrdinal(column)) ? null : r.GetString(r.GetOrdinal(column));
            bool Flag(string column) => r.GetInt32(r.GetOrdinal(column)) != 0;
            list.Add(new MailRule
            {
                Id = r.GetInt64(r.GetOrdinal("id")),
                Name = r.GetString(r.GetOrdinal("name")),
                Enabled = Flag("enabled"),
                AccountId = Text("account_id") is { } a ? Guid.Parse(a) : null,
                FromContains = Text("from_contains"),
                ToContains = Text("to_contains"),
                SubjectContains = Text("subject_contains"),
                MoveToFolder = Text("move_to_folder"),
                MarkRead = Flag("mark_read"),
                Flag = Flag("flag"),
                Delete = Flag("delete_message"),
                StopAfter = Flag("stop_after"),
                Order = r.GetInt32(r.GetOrdinal("sort_order")),
            });
        }

        return list;
    }

    /// <summary>Adds the rule (Id 0) or updates it. Returns it with its id.</summary>
    public async Task<MailRule> SaveRuleAsync(MailRule rule, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = rule.Id == 0
            ? """
              INSERT INTO rules (name, enabled, account_id, from_contains, to_contains, subject_contains, move_to_folder,
                  mark_read, flag, delete_message, stop_after, sort_order)
              VALUES ($name, $en, $a, $from, $to, $subj, $move, $read, $flag, $del, $stop,
                  COALESCE((SELECT MAX(sort_order) + 1 FROM rules), 0));
              SELECT last_insert_rowid();
              """
            : """
              UPDATE rules SET name = $name, enabled = $en, account_id = $a, from_contains = $from, to_contains = $to,
                  subject_contains = $subj, move_to_folder = $move, mark_read = $read, flag = $flag,
                  delete_message = $del, stop_after = $stop
              WHERE id = $id;
              SELECT $id;
              """;
        static object Text(string? v) => string.IsNullOrWhiteSpace(v) ? DBNull.Value : v.Trim();
        cmd.Parameters.AddWithValue("$id", rule.Id);
        cmd.Parameters.AddWithValue("$name", rule.Name.Trim());
        cmd.Parameters.AddWithValue("$en", rule.Enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$a", (object?)rule.AccountId?.ToString() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$from", Text(rule.FromContains));
        cmd.Parameters.AddWithValue("$to", Text(rule.ToContains));
        cmd.Parameters.AddWithValue("$subj", Text(rule.SubjectContains));
        cmd.Parameters.AddWithValue("$move", Text(rule.MoveToFolder));
        cmd.Parameters.AddWithValue("$read", rule.MarkRead ? 1 : 0);
        cmd.Parameters.AddWithValue("$flag", rule.Flag ? 1 : 0);
        cmd.Parameters.AddWithValue("$del", rule.Delete ? 1 : 0);
        cmd.Parameters.AddWithValue("$stop", rule.StopAfter ? 1 : 0);
        var id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
        return (await GetRulesAsync(ct).ConfigureAwait(false)).First(r => r.Id == id);
    }

    public async Task DeleteRuleAsync(long id, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM rules WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Puts the rules in this order (ids first to last).</summary>
    public async Task ReorderRulesAsync(IReadOnlyList<long> ids, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);
        for (var i = 0; i < ids.Count; i++)
        {
            await using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE rules SET sort_order = $o WHERE id = $id;";
            cmd.Parameters.AddWithValue("$o", i);
            cmd.Parameters.AddWithValue("$id", ids[i]);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------- mail with a person

    /// <summary>
    /// The newest cached messages from, to or copied to any of <paramref name="addresses"/> (not in Trash or Junk),
    /// one row per message even when Gmail keeps it in several folders.
    /// </summary>
    public async Task<IReadOnlyList<MessageSummary>> GetMailWithAsync(IEnumerable<string> addresses, int limit = 20,
        CancellationToken ct = default)
    {
        var list = addresses.Select(a => a.Trim()).Where(a => a.Contains('@')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) return [];

        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        var where = new List<string>();
        for (var i = 0; i < list.Count; i++)
        {
            where.Add($"(m.from_address = $a{i} COLLATE NOCASE OR m.to_list LIKE $l{i} ESCAPE '\\' OR m.cc_list LIKE $l{i} ESCAPE '\\')");
            cmd.Parameters.AddWithValue($"$a{i}", list[i]);
            var escaped = list[i].Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
            cmd.Parameters.AddWithValue($"$l{i}", $"%{escaped}%");
        }
        cmd.CommandText = $"""
            SELECT m.* FROM messages m JOIN folders f ON f.id = m.folder_id
            WHERE f.role NOT IN (4, 5) AND ({string.Join(" OR ", where)})
            ORDER BY m.date_utc DESC LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit * 3);
        var rows = await ReadMessagesAsync(cmd, ct).ConfigureAwait(false);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return rows.Where(m => m.MessageId is null || seen.Add(m.MessageId)).Take(limit).ToList();
    }

    /// <summary>When the newest message from any of <paramref name="addresses"/> came (not in Trash or Junk), or null.</summary>
    public async Task<DateTimeOffset?> GetLastHeardAsync(IEnumerable<string> addresses, CancellationToken ct = default)
    {
        var list = addresses.Select(a => a.Trim()).Where(a => a.Contains('@')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) return null;
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        for (var i = 0; i < list.Count; i++) cmd.Parameters.AddWithValue($"$a{i}", list[i]);
        cmd.CommandText = $"""
            SELECT MAX(m.date_utc) FROM messages m JOIN folders f ON f.id = m.folder_id
            WHERE f.role NOT IN (4, 5) AND m.from_address COLLATE NOCASE IN ({string.Join(", ", list.Select((_, i) => $"$a{i}"))});
            """;
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is long ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
    }

    // ------------------------------------------------------- flagged mail (Tasks page)

    /// <summary>
    /// Every flagged message (not in Trash or Junk), newest first, one row per message even when Gmail keeps it
    /// in several folders. The Tasks page shows these as "Flagged email".
    /// </summary>
    public async Task<IReadOnlyList<MessageSummary>> GetFlaggedAsync(int limit = 500, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT m.* FROM messages m JOIN folders f ON f.id = m.folder_id
            WHERE f.role NOT IN (4, 5) AND (m.flags & 4) <> 0
            ORDER BY m.date_utc DESC LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);
        var rows = await ReadMessagesAsync(cmd, ct).ConfigureAwait(false);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return rows.Where(m => m.MessageId is null || seen.Add(m.MessageId)).ToList();
    }

    // ------------------------------------------------------- unread mail (widget)

    /// <summary>
    /// The newest unread messages in the Inbox of every account, without snoozed ones, and how many unread there are in all.
    /// </summary>
    public async Task<(int Count, IReadOnlyList<(Guid AccountId, MessageSummary Message)> Newest)> GetUnreadInboxAsync(
        DateTimeOffset now, int limit, CancellationToken ct = default)
    {
        var total = 0;
        var newest = new List<(Guid AccountId, MessageSummary Message)>();
        foreach (var account in await GetAccountsAsync(ct).ConfigureAwait(false))
        {
            var snoozed = (await GetMarksAsync(account.Id, ct).ConfigureAwait(false))
                .Where(m => m.IsSnoozed(now)).Select(m => m.Key).ToHashSet();
            await using var db = await OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = db.CreateCommand();
            cmd.CommandText = """
                SELECT m.* FROM messages m JOIN folders f ON f.id = m.folder_id
                WHERE f.account_id = $a AND f.role = 1 AND (m.flags & 1) = 0
                ORDER BY m.date_utc DESC LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$a", account.Id.ToString());
            cmd.Parameters.AddWithValue("$limit", limit + snoozed.Count);
            var rows = await ReadMessagesAsync(cmd, ct).ConfigureAwait(false);
            newest.AddRange(rows.Where(m => !snoozed.Contains(MessageMark.KeyFor(m))).Select(m => (account.Id, m)));

            var counts = await GetUnreadCountsAsync(account.Id, ct).ConfigureAwait(false);
            total += (await GetFoldersAsync(account.Id, ct).ConfigureAwait(false))
                .Where(f => f.Role == FolderRole.Inbox).Sum(f => counts.GetValueOrDefault(f.Id));
            total -= rows.Count(m => snoozed.Contains(MessageMark.KeyFor(m)));
        }

        return (total, newest.OrderByDescending(m => m.Message.Date).Take(limit).ToList());
    }

    // ------------------------------------------------------- address suggestions

    /// <summary>
    /// Everyone in the cached mail, for address suggestions: who you wrote to (from Sent folders) and who wrote to you,
    /// with how often and how lately. <paramref name="limit"/> caps how many messages are read, newest first.
    /// </summary>
    public async Task<IReadOnlyList<ContactSighting>> GetContactSightingsAsync(int limit = 20000, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT f.role, m.from_name, m.from_address, m.to_list, m.cc_list, m.date_utc
            FROM messages m JOIN folders f ON f.id = m.folder_id
            WHERE f.role NOT IN (4, 5)
            ORDER BY m.date_utc DESC LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);
        var list = new List<ContactSighting>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            var date = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(5));
            if ((FolderRole)r.GetInt32(0) == FolderRole.Sent)
            {
                foreach (var a in AddressCodec.Decode(r.GetString(3)).Concat(AddressCodec.Decode(r.GetString(4))))
                    list.Add(new ContactSighting(a, date, Sent: true));
            }
            else if (!r.IsDBNull(2))
            {
                list.Add(new ContactSighting(new EmailAddress(r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2)), date, Sent: false));
            }
        }

        return list;
    }
}

public sealed partial class MailStore
{
    /// <summary>The cached messages of a folder with these UIDs, newest first.</summary>
    public async Task<IReadOnlyList<MessageSummary>> GetMessagesByUidsAsync(long folderId, IReadOnlyCollection<uint> uids,
        CancellationToken ct = default)
    {
        if (uids.Count == 0) return [];
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = $"""
            SELECT * FROM messages WHERE folder_id = $f AND uid IN ({string.Join(',', uids.Select(u => (long)u))})
            ORDER BY date_utc DESC, uid DESC;
            """;
        cmd.Parameters.AddWithValue("$f", folderId);
        return await ReadMessagesAsync(cmd, ct).ConfigureAwait(false);
    }
}
