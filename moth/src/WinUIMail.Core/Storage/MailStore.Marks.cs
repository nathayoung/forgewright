using System.Data.Common;
using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;

namespace WinUIMail.Core.Storage;

// Pin, snooze, pictures and theme marks, kept by Message-ID so they survive a message moving between folders.
public sealed partial class MailStore
{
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
}
