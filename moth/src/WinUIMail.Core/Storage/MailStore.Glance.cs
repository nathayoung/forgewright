using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;

namespace WinUIMail.Core.Storage;

// Mail other pages show: flagged mail (the Tasks page) and unread Inbox mail (the widget).
public sealed partial class MailStore
{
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
}
