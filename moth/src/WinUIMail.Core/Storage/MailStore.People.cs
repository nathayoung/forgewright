using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;

namespace WinUIMail.Core.Storage;

// People in the mail: mail with someone, when they last wrote, and the addresses seen (for suggestions).
public sealed partial class MailStore
{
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
