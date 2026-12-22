using WinUIMail.Core.Accounts;
using WinUIMail.Core.Model;

namespace WinUIMail.Core;

public sealed record ServerSearchResult(IReadOnlyList<MessageSummary> Messages, IReadOnlyList<string> Problems);

// Searching on the server, for mail that was never downloaded to this PC.
public sealed partial class MailService
{
    /// <summary>
    /// Searches the mail servers of every account (Gmail's All Mail, or Inbox, Sent and Archive elsewhere) for mail
    /// containing every word, downloads the summaries of up to <paramref name="perAccount"/> of the newest matches that
    /// weren't on this PC, and returns every match, newest first. Accounts that can't be reached are listed in
    /// <see cref="ServerSearchResult.Problems"/>.
    /// </summary>
    public async Task<ServerSearchResult> SearchServerAsync(string text, int perAccount = 100, CancellationToken ct = default)
    {
        var found = new List<MessageSummary>();
        var problems = new List<string>();
        var search = Search.MailSearch.Parse(text);
        if (search.IsEmpty) return new ServerSearchResult(found, problems);
        foreach (var account in await _store.GetAccountsAsync(ct).ConfigureAwait(false))
        {
            try
            {
                var folders = await _store.GetFoldersAsync(account.Id, ct).ConfigureAwait(false);
                // Only folders synced before: a first sync would otherwise skip the newest mail.
                var targets = folders.Where(f => f.CanSelect && f.UidValidity is not null).ToList();
                var all = targets.FirstOrDefault(f => f.Role == FolderRole.All);
                targets = all is not null
                    ? [all]
                    : targets.Where(f => f.Role is FolderRole.Inbox or FolderRole.Sent or FolderRole.Archive).ToList();
                if (targets.Count == 0) continue;

                await using var session = await ConnectAsync(account, ct).ConfigureAwait(false);
                foreach (var folder in targets)
                {
                    var status = await session.OpenFolderAsync(folder.FullName, ct).ConfigureAwait(false);
                    if (status.UidValidity != folder.UidValidity) continue; // renumbered: the next sync sorts it out
                    var uids = await session.SearchAsync(text.Trim(), ct).ConfigureAwait(false);
                    var newest = uids.OrderByDescending(u => u).Take(perAccount).ToList();
                    if (newest.Count == 0) continue;
                    var cached = await _store.GetUidFlagsAsync(folder.Id, ct).ConfigureAwait(false);
                    var missing = newest.Where(u => !cached.ContainsKey(u)).ToList();
                    foreach (var batch in missing.Chunk(100))
                    {
                        var summaries = await session.FetchSummariesAsync(batch, ct).ConfigureAwait(false);
                        await _store.UpsertMessagesAsync(folder.Id, summaries.Select(Sync.MailSyncEngine.ToSummary), ct).ConfigureAwait(false);
                    }

                    found.AddRange((await _store.GetMessagesByUidsAsync(folder.Id, newest, ct).ConfigureAwait(false)).Where(search.MatchesState));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                problems.Add($"{account.EmailAddress}: {MailErrorMessages.Describe(ex, account)}");
            }
        }

        return new ServerSearchResult(found.OrderByDescending(m => m.Date).ToList(), problems);
    }
}
