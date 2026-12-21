using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;

namespace WinUIMail.Core;

// Everyday actions: copy, junk, block, mark a whole folder read, empty a folder, and making, renaming and
// deleting folders. Each one changes the server, so other mail apps see it too.
public sealed partial class MailService
{
    /// <summary>Copies a message to another folder of the same account. The copy shows up after that folder's next sync.</summary>
    public async Task CopyAsync(long messageId, long destinationFolderId, CancellationToken ct = default)
    {
        var (summary, folder, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);
        var dest = await RequireFolderAsync(destinationFolderId, ct).ConfigureAwait(false);
        if (dest.AccountId != account.Id) throw new InvalidOperationException("Cannot copy between accounts.");
        if (dest.Id == folder.Id) return;
        await using var session = await ConnectAsync(account, ct).ConfigureAwait(false);
        await session.OpenFolderAsync(folder.FullName, ct).ConfigureAwait(false);
        await session.CopyAsync([summary.Uid], dest.FullName, ct).ConfigureAwait(false);
    }

    /// <summary>Moves a message to the account's Junk folder. False when the account has none.</summary>
    public async Task<bool> MoveToJunkAsync(long messageId, ICollection<MovedMessage>? undo = null, CancellationToken ct = default) =>
        await MoveToRoleAsync(messageId, FolderRole.Junk, undo, ct).ConfigureAwait(false);

    /// <summary>Moves a message out of Junk, back to the Inbox.</summary>
    public async Task<bool> NotJunkAsync(long messageId, ICollection<MovedMessage>? undo = null, CancellationToken ct = default) =>
        await MoveToRoleAsync(messageId, FolderRole.Inbox, undo, ct).ConfigureAwait(false);

    private async Task<bool> MoveToRoleAsync(long messageId, FolderRole role, ICollection<MovedMessage>? undo, CancellationToken ct)
    {
        var (_, folder, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);
        var target = await FindFolderAsync(account.Id, role, ct).ConfigureAwait(false);
        if (target is null) return false;
        if (target.Id != folder.Id) await MoveAsync(messageId, target.Id, undo, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Blocks the sender of a message: a rule (first in the list) sends their future mail to Trash, and this message
    /// goes to Trash now. Returns the rule, which can be removed in Settings > Rules.
    /// </summary>
    public async Task<MailRule> BlockSenderAsync(long messageId, CancellationToken ct = default)
    {
        var (summary, _, _) = await ResolveAsync(messageId, ct).ConfigureAwait(false);
        var address = summary.From?.Address;
        if (string.IsNullOrWhiteSpace(address)) throw new InvalidOperationException("This message has no sender address.");
        var rules = await _store.GetRulesAsync(ct).ConfigureAwait(false);
        var existing = rules.FirstOrDefault(r => r.Delete && string.Equals(r.FromContains, address, StringComparison.OrdinalIgnoreCase));
        var rule = existing;
        if (rule is null)
        {
            rule = await _store.SaveRuleAsync(new MailRule
            {
                Name = $"Block {address}",
                FromContains = address,
                Delete = true,
                StopAfter = true,
            }, ct).ConfigureAwait(false);
            // First, so no other rule moves the mail somewhere else before it is deleted.
            await _store.ReorderRulesAsync([rule.Id, .. rules.Select(r => r.Id)], ct).ConfigureAwait(false);
        }
        await DeleteAsync(messageId, ct: ct).ConfigureAwait(false);
        return rule;
    }

    /// <summary>Marks everything in a folder read, on the server too (including mail not downloaded to this PC).</summary>
    public async Task MarkFolderReadAsync(long folderId, CancellationToken ct = default)
    {
        var folder = await RequireFolderAsync(folderId, ct).ConfigureAwait(false);
        var account = await RequireAccountAsync(folder.AccountId, ct).ConfigureAwait(false);
        await using (var session = await ConnectAsync(account, ct).ConfigureAwait(false))
        {
            await session.OpenFolderAsync(folder.FullName, ct).ConfigureAwait(false);
            var all = await session.GetAllUidsAsync(ct).ConfigureAwait(false);
            await session.AddFlagsAsync(all, MessageFlags.Seen, ct).ConfigureAwait(false);
        }
        var cached = await _store.GetUidFlagsAsync(folder.Id, ct).ConfigureAwait(false);
        await _store.UpdateFlagsAsync(folder.Id,
            cached.Where(p => !p.Value.HasFlag(MessageFlags.Seen)).ToDictionary(p => p.Key, p => p.Value | MessageFlags.Seen), ct)
            .ConfigureAwait(false);
    }

    /// <summary>Deletes everything in a folder for good (meant for Trash and Junk).</summary>
    public async Task<int> EmptyFolderAsync(long folderId, CancellationToken ct = default)
    {
        var folder = await RequireFolderAsync(folderId, ct).ConfigureAwait(false);
        var account = await RequireAccountAsync(folder.AccountId, ct).ConfigureAwait(false);
        int count;
        await using (var session = await ConnectAsync(account, ct).ConfigureAwait(false))
        {
            await session.OpenFolderAsync(folder.FullName, ct).ConfigureAwait(false);
            var all = await session.GetAllUidsAsync(ct).ConfigureAwait(false);
            count = all.Count;
            await session.DeleteAsync(all, ct).ConfigureAwait(false);
        }
        var cached = await _store.GetUidFlagsAsync(folder.Id, ct).ConfigureAwait(false);
        await _store.DeleteMessagesAsync(folder.Id, cached.Keys, ct).ConfigureAwait(false);
        return count;
    }

    /// <summary>Makes a new folder inside <paramref name="parentFolderId"/>, or at the top level of the account when that is null.</summary>
    public async Task<MailFolder> CreateFolderAsync(Guid accountId, long? parentFolderId, string name, CancellationToken ct = default)
    {
        name = CheckFolderName(name);
        var account = await RequireAccountAsync(accountId, ct).ConfigureAwait(false);
        var parent = parentFolderId is { } pid ? await RequireFolderAsync(pid, ct).ConfigureAwait(false) : null;
        if (parent is not null && parent.AccountId != accountId) throw new InvalidOperationException("That folder is in another account.");
        if (parent?.Delimiter is { } d && name.Contains(d)) throw new InvalidOperationException($"A folder name can't contain \"{d}\".");

        await using var session = await ConnectAsync(account, ct).ConfigureAwait(false);
        var fullName = await session.CreateFolderAsync(parent?.FullName, name, ct).ConfigureAwait(false);
        var folders = await _sync.SyncFoldersAsync(account, session, ct).ConfigureAwait(false);
        return folders.FirstOrDefault(f => f.FullName == fullName)
               ?? throw new InvalidOperationException("The server made the folder but didn't list it.");
    }

    /// <summary>Renames a folder in place (folders the server uses for Inbox, Sent, Trash and so on can't be renamed).</summary>
    public async Task RenameFolderAsync(long folderId, string newName, CancellationToken ct = default)
    {
        newName = CheckFolderName(newName);
        var folder = await RequireFolderAsync(folderId, ct).ConfigureAwait(false);
        if (folder.Role != FolderRole.Other) throw new InvalidOperationException($"\"{folder.DisplayName}\" can't be renamed.");
        if (folder.Delimiter is { } d && newName.Contains(d)) throw new InvalidOperationException($"A folder name can't contain \"{d}\".");
        var account = await RequireAccountAsync(folder.AccountId, ct).ConfigureAwait(false);

        await using var session = await ConnectAsync(account, ct).ConfigureAwait(false);
        var newFullName = await session.RenameFolderInPlaceAsync(folder.FullName, newName, ct).ConfigureAwait(false);
        if (folder.Delimiter is { } delimiter)
            await _store.RenameFolderTreeAsync(account.Id, folder.FullName, newFullName, delimiter, ct).ConfigureAwait(false);
        await _sync.SyncFoldersAsync(account, session, ct).ConfigureAwait(false);
    }

    /// <summary>Deletes a folder, its subfolders and all their mail, on the server. Special folders can't be deleted.</summary>
    public async Task DeleteFolderAsync(long folderId, CancellationToken ct = default)
    {
        var folder = await RequireFolderAsync(folderId, ct).ConfigureAwait(false);
        if (folder.Role != FolderRole.Other) throw new InvalidOperationException($"\"{folder.DisplayName}\" can't be deleted.");
        var account = await RequireAccountAsync(folder.AccountId, ct).ConfigureAwait(false);

        await using var session = await ConnectAsync(account, ct).ConfigureAwait(false);
        // Children first: some servers refuse to delete a folder that still has subfolders.
        var all = await _store.GetFoldersAsync(account.Id, ct).ConfigureAwait(false);
        if (folder.Delimiter is { } d)
        {
            foreach (var child in all.Where(f => f.FullName.StartsWith(folder.FullName + d, StringComparison.Ordinal))
                         .OrderByDescending(f => f.FullName.Length))
                await session.DeleteFolderAsync(child.FullName, ct).ConfigureAwait(false);
        }
        await session.DeleteFolderAsync(folder.FullName, ct).ConfigureAwait(false);
        await _sync.SyncFoldersAsync(account, session, ct).ConfigureAwait(false);
    }

    private static string CheckFolderName(string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new InvalidOperationException("Type a name for the folder.");
        if (name.IndexOfAny(['*', '%']) >= 0) throw new InvalidOperationException("A folder name can't contain * or %.");
        return name;
    }
}
