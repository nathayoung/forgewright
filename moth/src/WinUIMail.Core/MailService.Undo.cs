using System.Collections.Concurrent;
using WinUIMail.Core.Model;

namespace WinUIMail.Core;

/// <summary>A message that was moved: enough to find it again in its new folder, where the server gave it a new number.</summary>
public sealed record MovedMessage(long FromFolderId, long ToFolderId, string MessageId);

// Undo for delete, archive, junk and move.
public sealed partial class MailService
{
    /// <summary>Mail Undo put back in a folder, so <see cref="ProcessNewMailAsync"/> doesn't take it for new mail.</summary>
    private readonly ConcurrentDictionary<(long FolderId, string MessageId), bool> _broughtBack = new();

    /// <summary>
    /// Moves messages back to where they were and refreshes that folder's copy on this PC. Returns how many came back;
    /// one that is no longer where it was put (moved again, or deleted for good) is left alone.
    /// </summary>
    public async Task<int> UndoMovesAsync(IReadOnlyCollection<MovedMessage> moves, CancellationToken ct = default)
    {
        var back = 0;
        foreach (var group in moves.GroupBy(m => (m.FromFolderId, m.ToFolderId)))
        {
            var home = await RequireFolderAsync(group.Key.FromFolderId, ct).ConfigureAwait(false);
            var current = await RequireFolderAsync(group.Key.ToFolderId, ct).ConfigureAwait(false);
            var account = await RequireAccountAsync(home.AccountId, ct).ConfigureAwait(false);
            await using var session = await ConnectAsync(account, ct).ConfigureAwait(false);
            await session.OpenFolderAsync(current.FullName, ct).ConfigureAwait(false);

            var uids = new List<uint>();
            foreach (var id in group.Select(m => m.MessageId).Distinct())
            {
                // Servers match part of an id, so check each find before moving it. The newest is the one just moved.
                var found = await session.FindByMessageIdAsync(id, ct).ConfigureAwait(false);
                if (found.Count == 0) continue;
                var exact = (await session.FetchSummariesAsync(found, ct).ConfigureAwait(false))
                    .Where(m => m.MessageId == id).Select(m => m.Uid).ToList();
                if (exact.Count == 0) continue;
                uids.Add(exact.Max());
                _broughtBack[(home.Id, id)] = true;
            }

            if (uids.Count == 0) continue;
            await session.MoveAsync(uids, home.FullName, ct).ConfigureAwait(false);
            back += uids.Count;
            await _store.DeleteMessagesAsync(current.Id, uids, ct).ConfigureAwait(false);
            await _sync.SyncFolderAsync(home, session, ct).ConfigureAwait(false);
        }

        return back;
    }
}
