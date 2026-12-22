using WinUIMail.Core.Accounts;
using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;

namespace WinUIMail.Core;

/// <summary>What arrived in an Inbox since the last check, after the rules ran.</summary>
public sealed record NewMailResult(IReadOnlyList<MessageSummary> Arrived, int ChangedByRules, IReadOnlyList<string> RuleProblems)
{
    public static NewMailResult Empty { get; } = new([], 0, []);
}

// New mail and rules: what arrived since the last sync, and running the rules on it.
public sealed partial class MailService
{
    /// <summary>
    /// Call after syncing an account: runs the rules on mail that arrived in its Inbox since the last call, and returns
    /// what is still in the Inbox and unread (for new-mail alerts). The first call for an Inbox only remembers where it
    /// is, so the mail that was already there is neither alerted nor run through the rules.
    /// </summary>
    public async Task<NewMailResult> ProcessNewMailAsync(Guid accountId, CancellationToken ct = default)
    {
        var account = await RequireAccountAsync(accountId, ct).ConfigureAwait(false);
        var inbox = await FindFolderAsync(account.Id, FolderRole.Inbox, ct).ConfigureAwait(false);
        if (inbox is null || inbox.UidValidity is null) return NewMailResult.Empty; // never synced yet

        var mark = await _store.GetNewMailMarkAsync(inbox.Id, ct).ConfigureAwait(false);
        var highest = await _store.GetHighestUidAsync(inbox.Id, ct).ConfigureAwait(false) ?? 0;
        if (mark is null || highest < mark)
        {
            // First time, or the server renumbered the folder: start from here.
            await _store.SetNewMailMarkAsync(inbox.Id, highest, ct).ConfigureAwait(false);
            return NewMailResult.Empty;
        }

        var arrived = await _store.GetMessagesAboveUidAsync(inbox.Id, mark.Value, ct).ConfigureAwait(false);
        if (arrived.Count == 0) return NewMailResult.Empty;
        await _store.SetNewMailMarkAsync(inbox.Id, arrived.Max(m => m.Uid), ct).ConfigureAwait(false);
        // Mail brought back with Undo gets a new number on the server, but it isn't new.
        arrived = arrived.Where(m => m.MessageId is null || !_broughtBack.TryRemove((inbox.Id, m.MessageId), out _)).ToList();
        if (arrived.Count == 0) return NewMailResult.Empty;

        var rules = await _store.GetRulesAsync(ct).ConfigureAwait(false);
        var outcomes = await ApplyRulesAsync(account, rules, arrived, ct).ConfigureAwait(false);
        var stayed = outcomes
            .Where(o => !o.LeftInbox && !o.MarkedRead && !o.Message.IsRead)
            .Select(o => o.Message)
            .OrderByDescending(m => m.Date)
            .ToList();
        return new NewMailResult(stayed, outcomes.Count(o => o.Moved || o.Deleted || o.MarkedRead || o.Flagged), outcomes
            .Where(o => o.Error is not null).Select(o => o.Error!).ToList());
    }

    /// <summary>Runs the rules (or just <paramref name="onlyRule"/>) on everything in every Inbox now. Returns how many messages they changed.</summary>
    public async Task<int> RunRulesNowAsync(MailRule? onlyRule = null, CancellationToken ct = default)
    {
        var rules = onlyRule is null ? await _store.GetRulesAsync(ct).ConfigureAwait(false) : [onlyRule with { Enabled = true }];
        var changed = 0;
        foreach (var account in await _store.GetAccountsAsync(ct).ConfigureAwait(false))
        {
            if (await FindFolderAsync(account.Id, FolderRole.Inbox, ct).ConfigureAwait(false) is not { } inbox) continue;
            var messages = await _store.GetMessagesAsync(inbox.Id, 0, 5000, ct).ConfigureAwait(false);
            var outcomes = await ApplyRulesAsync(account, rules, messages, ct).ConfigureAwait(false);
            changed += outcomes.Count(o => o.Moved || o.Deleted || o.MarkedRead || o.Flagged);
        }

        return changed;
    }

    private async Task<List<RuleOutcomeWithError>> ApplyRulesAsync(MailAccount account, IReadOnlyList<MailRule> rules,
        IReadOnlyList<MessageSummary> messages, CancellationToken ct)
    {
        var outcomes = new List<RuleOutcomeWithError>();
        var folders = rules.Count == 0 ? [] : await _store.GetFoldersAsync(account.Id, ct).ConfigureAwait(false);
        foreach (var message in messages)
        {
            var plan = rules.Count == 0 ? null : RuleEngine.Plan(rules, message, account.Id);
            if (plan is null)
            {
                outcomes.Add(new RuleOutcomeWithError(message, false, false, false, false, null));
                continue;
            }

            bool read = false, flagged = false, moved = false, deleted = false;
            string? error = null;
            try
            {
                if (plan.MarkRead && !message.IsRead)
                {
                    await SetReadAsync(message.Id, true, ct).ConfigureAwait(false);
                    read = true;
                }

                if (plan.Flag && !message.IsFlagged)
                {
                    await SetFlaggedAsync(message.Id, true, ct).ConfigureAwait(false);
                    flagged = true;
                }

                if (plan.Delete)
                {
                    await DeleteAsync(message.Id, ct: ct).ConfigureAwait(false);
                    deleted = true;
                }
                else if (plan.MoveToFolder is { } target)
                {
                    var dest = folders.FirstOrDefault(f => f.CanSelect && string.Equals(f.FullName, target, StringComparison.Ordinal))
                               ?? folders.FirstOrDefault(f => f.CanSelect && string.Equals(f.DisplayName, target, StringComparison.CurrentCultureIgnoreCase));
                    if (dest is not null && dest.Id != message.FolderId)
                    {
                        await MoveAsync(message.Id, dest.Id, ct: ct).ConfigureAwait(false);
                        moved = true;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                error = $"A rule couldn't finish on \u201C{message.Subject}\u201D: {MailErrorMessages.Describe(ex, account)}";
            }

            var updated = read ? message with { Flags = message.Flags | MessageFlags.Seen } : message;
            outcomes.Add(new RuleOutcomeWithError(updated, moved, deleted, read, flagged, error));
        }

        return outcomes;
    }

    private sealed record RuleOutcomeWithError(MessageSummary Message, bool Moved, bool Deleted, bool MarkedRead, bool Flagged, string? Error)
    {
        public bool LeftInbox => Moved || Deleted;
    }

    public Task<IReadOnlyList<MailRule>> GetRulesAsync(CancellationToken ct = default) => _store.GetRulesAsync(ct);

    public Task<MailRule> SaveRuleAsync(MailRule rule, CancellationToken ct = default) => _store.SaveRuleAsync(rule, ct);

    public Task DeleteRuleAsync(long ruleId, CancellationToken ct = default) => _store.DeleteRuleAsync(ruleId, ct);

    /// <summary>Saves the rules' running order: <paramref name="ruleIds"/> first to last.</summary>
    public Task ReorderRulesAsync(IReadOnlyList<long> ruleIds, CancellationToken ct = default) =>
        _store.ReorderRulesAsync(ruleIds, ct);
}
