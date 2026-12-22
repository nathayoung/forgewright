using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;

namespace WinUIMail.Core;

// Conversations: the other messages of the same thread.
public sealed partial class MailService
{
    /// <summary>
    /// The whole conversation a message is in, oldest first, from every folder of its account but Trash and Junk (so
    /// your own replies in Sent show too). Copies of one message in several folders (Gmail labels) show once.
    /// </summary>
    public async Task<IReadOnlyList<MessageSummary>> GetConversationAsync(long messageId, CancellationToken ct = default)
    {
        var (summary, folder, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);
        var ids = Conversations.IdsOf(summary).ToHashSet(StringComparer.Ordinal);
        var found = new Dictionary<long, MessageSummary> { [summary.Id] = summary };
        // Two rounds reach replies to replies whose References header was cut short.
        for (var round = 0; round < 2 && ids.Count > 0; round++)
        {
            var related = await _store.GetRelatedMessagesAsync(account.Id, ids, ct).ConfigureAwait(false);
            var before = ids.Count;
            foreach (var m in related)
            {
                found[m.Id] = m;
                foreach (var id in Conversations.IdsOf(m)) ids.Add(id);
            }

            if (ids.Count == before) break;
        }

        var folders = (await _store.GetFoldersAsync(account.Id, ct).ConfigureAwait(false)).ToDictionary(f => f.Id);
        return found.Values
            // One copy per Message-ID: the one in this folder, else not Gmail's All Mail.
            .GroupBy(m => m.MessageId is { Length: > 0 } id ? id : $"#{m.Id}")
            .Select(g => g.OrderBy(m => m.FolderId == folder.Id ? 0 : 1)
                .ThenBy(m => folders.TryGetValue(m.FolderId, out var f) && f.Role == FolderRole.All ? 1 : 0)
                .First())
            .OrderBy(m => m.Date)
            .ToList();
    }
}
