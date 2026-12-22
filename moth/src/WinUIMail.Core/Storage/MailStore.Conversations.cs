using WinUIMail.Core.Model;

namespace WinUIMail.Core.Storage;

// Conversations: messages linked by their reply headers.
public sealed partial class MailStore
{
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
}
