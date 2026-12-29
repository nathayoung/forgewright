using Moth.Core.Mail;
using Moth.Core.Model;

namespace Moth.Core;

// Actions on one message: copy, junk and block. Each one changes the server, so other mail apps see it too.
public sealed partial class MailService
{
    /// <summary>Copies a message to another folder of the same account. The copy shows up after that folder's next sync.</summary>
    public async Task CopyAsync(long messageId, long destinationFolderId, CancellationToken ct = default)
    {
        var (summary, folder, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);
        var dest = await RequireFolderAsync(destinationFolderId, ct).ConfigureAwait(false);
        if (dest.AccountId != account.Id) throw new InvalidOperationException("Cannot copy between accounts.");
        if (dest.Id == folder.Id) return;
        await _warm.RunAsync(account, folder.FullName, session => session.CopyAsync([summary.Uid], dest.FullName, ct), ct)
            .ConfigureAwait(false);
    }

    /// <summary>Moves a message to the account's Junk folder. False when the account has none.</summary>
    public Task<bool> MoveToJunkAsync(long messageId, ICollection<MovedMessage>? undo = null, CancellationToken ct = default) =>
        MoveToRoleAsync([messageId], [FolderRole.Junk], undo, ct);

    /// <summary>Moves a message out of Junk, back to the Inbox.</summary>
    public Task<bool> NotJunkAsync(long messageId, ICollection<MovedMessage>? undo = null, CancellationToken ct = default) =>
        MoveToRoleAsync([messageId], [FolderRole.Inbox], undo, ct);

    /// <summary>Moves messages to their account's Archive folder (Gmail: All Mail). False when an account has none.</summary>
    public Task<bool> MoveToArchiveAsync(IReadOnlyCollection<long> messageIds, ICollection<MovedMessage>? undo = null, CancellationToken ct = default) =>
        MoveToRoleAsync(messageIds, [FolderRole.Archive, FolderRole.All], undo, ct);

    /// <summary>
    /// Moves messages to their account's first folder with one of these <paramref name="roles"/>. False when an account
    /// has no such folder; its messages stay where they are.
    /// </summary>
    public async Task<bool> MoveToRoleAsync(IReadOnlyCollection<long> messageIds, IReadOnlyCollection<FolderRole> roles,
        ICollection<MovedMessage>? undo = null, CancellationToken ct = default)
    {
        var all = true;
        await ForEachFolderAsync(messageIds, async (messages, folder, account) =>
        {
            var target = (await _store.GetFoldersAsync(account.Id, ct).ConfigureAwait(false)).FirstOrDefault(f => roles.Contains(f.Role));
            if (target is null) all = false;
            else await MoveAsync(messages, folder, account, target, undo, ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
        return all;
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
}
