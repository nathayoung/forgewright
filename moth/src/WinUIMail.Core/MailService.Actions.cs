using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;

namespace WinUIMail.Core;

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
}
