using MimeKit;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;

namespace WinUIMail.Core;

/// <summary>New mail and rules, pin and snooze, conversations, server search, unsubscribe, invitations, attachments.</summary>
public sealed partial class MailService
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>For one-click unsubscribe; tests put in their own.</summary>
    public HttpClient Http { get; set; } = SharedHttp;

    // ------------------------------------------------------------ new mail and rules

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

    // ------------------------------------------------------------ pin and snooze

    public Task<IReadOnlyList<MessageMark>> GetMarksAsync(CancellationToken ct = default) => _store.GetMarksAsync(null, ct);

    /// <summary>Pins a message to the top of its list, or unpins it. Kept on this PC.</summary>
    public async Task SetPinnedAsync(long messageId, bool pinned, CancellationToken ct = default)
    {
        var mark = await MarkOfAsync(messageId, ct).ConfigureAwait(false);
        await _store.SaveMarkAsync(mark with { Pinned = pinned }, ct).ConfigureAwait(false);
    }

    /// <summary>Whether the person allowed this message's pictures to load from the sender's server.</summary>
    public async Task<bool> GetImagesAllowedAsync(long messageId, CancellationToken ct = default) =>
        (await MarkOfAsync(messageId, ct).ConfigureAwait(false)).ShowImages;

    /// <summary>Allows or blocks one message's pictures. Remembered on this PC, also when the message moves.</summary>
    public async Task SetImagesAllowedAsync(long messageId, bool allowed, CancellationToken ct = default)
    {
        var mark = await MarkOfAsync(messageId, ct).ConfigureAwait(false);
        await _store.SaveMarkAsync(mark with { ShowImages = allowed }, ct).ConfigureAwait(false);
    }

    /// <summary>Whether a message shows in light or dark by itself, or like the rest of Moth.</summary>
    public async Task<MessageTheme> GetMessageThemeAsync(long messageId, CancellationToken ct = default) =>
        (await MarkOfAsync(messageId, ct).ConfigureAwait(false)).Theme;

    /// <summary>Shows one message in light or dark, whatever the rest of Moth uses. Remembered on this PC.</summary>
    public async Task SetMessageThemeAsync(long messageId, MessageTheme theme, CancellationToken ct = default)
    {
        var mark = await MarkOfAsync(messageId, ct).ConfigureAwait(false);
        await _store.SaveMarkAsync(mark with { Theme = theme }, ct).ConfigureAwait(false);
    }

    /// <summary>Hides a message until <paramref name="until"/>; then it comes back at the top, unread.</summary>
    public async Task SnoozeAsync(long messageId, DateTimeOffset until, CancellationToken ct = default)
    {
        var mark = await MarkOfAsync(messageId, ct).ConfigureAwait(false);
        await _store.SaveMarkAsync(mark with { SnoozedUntilUtc = until.ToUniversalTime() }, ct).ConfigureAwait(false);
    }

    /// <summary>Brings a snoozed message back now, without marking it unread.</summary>
    public async Task UnsnoozeAsync(long messageId, CancellationToken ct = default)
    {
        var mark = await MarkOfAsync(messageId, ct).ConfigureAwait(false);
        await _store.SaveMarkAsync(mark with { SnoozedUntilUtc = null }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Ends every snooze whose time has come: the message is marked unread (on the server too) and sorts as if it just
    /// arrived. Returns the messages that came back, for a notification.
    /// </summary>
    public async Task<IReadOnlyList<MessageSummary>> WakeSnoozedAsync(DateTimeOffset? now = null, CancellationToken ct = default)
    {
        var at = now ?? _clock.GetUtcNow();
        var woken = new List<MessageSummary>();
        foreach (var mark in await _store.GetMarksAsync(null, ct).ConfigureAwait(false))
        {
            if (mark.SnoozedUntilUtc is not { } until || until > at) continue;
            await _store.SaveMarkAsync(mark with { SnoozedUntilUtc = null, WokeUtc = until }, ct).ConfigureAwait(false);
            var copies = await _store.FindByMarkKeyAsync(mark.AccountId, mark.Key, ct).ConfigureAwait(false);
            if (copies.Count == 0) continue; // deleted meanwhile
            var message = copies[0];
            try
            {
                if (message.IsRead)
                {
                    await SetReadAsync(message.Id, false, ct).ConfigureAwait(false);
                    message = message with { Flags = message.Flags & ~MessageFlags.Seen };
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Offline: it still comes back to the top; it just stays read.
            }

            woken.Add(message);
        }

        return woken;
    }

    private async Task<MessageMark> MarkOfAsync(long messageId, CancellationToken ct)
    {
        var (summary, _, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);
        var key = MessageMark.KeyFor(summary);
        return (await _store.GetMarksAsync(account.Id, ct).ConfigureAwait(false)).FirstOrDefault(m => m.Key == key)
               ?? new MessageMark { AccountId = account.Id, Key = key };
    }

    // ------------------------------------------------------------ conversations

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

    // ------------------------------------------------------------ server search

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

    // ---------------------------------------------------------------- unsubscribe

    /// <summary>
    /// Unsubscribes from the mailing list a message came from, the way its List-Unsubscribe header asks: a one-click
    /// request to the list's server, or an unsubscribe email sent from the account. When the list only offers a web
    /// page, nothing is done and the result carries the page to open.
    /// </summary>
    public async Task<UnsubscribeResult> UnsubscribeAsync(long messageId, CancellationToken ct = default)
    {
        var body = await GetBodyAsync(messageId, ct).ConfigureAwait(false);
        if (body.Unsubscribe is not { } info) return new UnsubscribeResult(UnsubscribeMethod.None, false, null);
        var (_, _, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);

        switch (info.Method)
        {
            case UnsubscribeMethod.OneClick:
                using (var content = new FormUrlEncodedContent([new KeyValuePair<string, string>("List-Unsubscribe", "One-Click")]))
                {
                    using var response = await Http.PostAsync(info.WebLink, content, ct).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode) return new UnsubscribeResult(UnsubscribeMethod.OneClick, true, null);
                }

                // The list's server refused: fall back to email, or its page.
                if (info.MailTo is not null) goto case UnsubscribeMethod.Email;
                return new UnsubscribeResult(UnsubscribeMethod.WebPage, false, info.WebLink);

            case UnsubscribeMethod.Email:
                var mime = new MimeMessage();
                mime.From.Add(new MailboxAddress(account.DisplayName, account.EmailAddress));
                mime.To.Add(MailboxAddress.Parse(info.MailTo!));
                mime.Subject = info.MailSubject ?? "unsubscribe";
                mime.Body = new TextPart("plain") { Text = info.MailBody ?? "unsubscribe" };
                mime.Date = _clock.GetLocalNow();
                var credential = await GetCredentialAsync(account, ct).ConfigureAwait(false);
                await _sender.SendAsync(account, credential, mime, ct).ConfigureAwait(false);
                return new UnsubscribeResult(UnsubscribeMethod.Email, true, null);

            case UnsubscribeMethod.WebPage:
                return new UnsubscribeResult(UnsubscribeMethod.WebPage, false, info.WebLink);

            default:
                return new UnsubscribeResult(UnsubscribeMethod.None, false, null);
        }
    }

    // ---------------------------------------------------------------- invitations

    /// <summary>
    /// Answers the meeting invitation in a message by email (an iCalendar REPLY to the organizer, which updates their
    /// calendar), from the account it arrived in. Returns the invitation answered.
    /// </summary>
    public async Task<CalendarInvite> RespondToInviteAsync(long messageId, InviteResponse response, CancellationToken ct = default)
    {
        var body = await GetBodyAsync(messageId, ct).ConfigureAwait(false);
        var invite = CalendarInvite.Parse(body.InviteIcs)
                     ?? throw new InvalidOperationException("This message has no invitation to answer.");
        if (!invite.WantsAnswer || invite.OrganizerEmail is null)
            throw new InvalidOperationException("This invitation doesn't ask for an answer.");
        var (_, _, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);

        // Answer as whichever invited address is this account's (aliases), else the account's own.
        var me = invite.AttendeeEmails.FirstOrDefault(a => a.Equals(account.EmailAddress, StringComparison.OrdinalIgnoreCase))
                 ?? account.EmailAddress;
        var ics = invite.BuildReply(me, account.DisplayName, response, _clock.GetUtcNow());
        var verb = response switch
        {
            InviteResponse.Accept => "accepted",
            InviteResponse.Tentative => "tentatively accepted",
            _ => "declined",
        };

        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(account.DisplayName, me));
        mime.To.Add(new MailboxAddress(invite.OrganizerName ?? "", invite.OrganizerEmail));
        mime.Subject = invite.ReplySubject(response);
        mime.Date = _clock.GetLocalNow();
        var calendarPart = new TextPart("calendar") { Text = ics };
        calendarPart.ContentType.Parameters.Add("method", "REPLY");
        calendarPart.ContentType.Charset = "utf-8";
        mime.Body = new MultipartAlternative
        {
            new TextPart("plain") { Text = $"{account.DisplayName} has {verb} this invitation." },
            calendarPart,
        };

        var credential = await GetCredentialAsync(account, ct).ConfigureAwait(false);
        await _sender.SendAsync(account, credential, mime, ct).ConfigureAwait(false);
        return invite;
    }

    // ---------------------------------------------------------------- attachments

    /// <summary>
    /// Downloads one attachment of a message (by its place in <see cref="MessageBody.Attachments"/>), decoded, to
    /// preview, open or save it. An attached email comes back as an .eml file.
    /// </summary>
    public async Task<AttachmentData> GetAttachmentAsync(long messageId, int index, CancellationToken ct = default)
    {
        var (summary, folder, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);
        await using var session = await ConnectAsync(account, ct).ConfigureAwait(false);
        await session.OpenFolderAsync(folder.FullName, ct).ConfigureAwait(false);
        var mime = await session.FetchMessageAsync(summary.Uid, ct).ConfigureAwait(false);
        var part = mime.Attachments.ElementAtOrDefault(index)
                   ?? throw new InvalidOperationException("That attachment is no longer in the message.");
        using var data = new MemoryStream();
        string name;
        if (part is MessagePart { Message: { } attached })
        {
            await attached.WriteToAsync(data, ct).ConfigureAwait(false);
            name = SuggestedFileName(attached.Subject);
            return new AttachmentData(name, "message/rfc822", data.ToArray());
        }

        if (part is MimePart { Content: { } content } mimePart)
        {
            await content.DecodeToAsync(data, ct).ConfigureAwait(false);
            name = string.IsNullOrWhiteSpace(mimePart.FileName) ? "attachment" : Path.GetFileName(mimePart.FileName);
            return new AttachmentData(name, part.ContentType.MimeType, data.ToArray());
        }

        throw new InvalidOperationException("That attachment is empty.");
    }

    // ---------------------------------------------------------------- address suggestions

    /// <summary>
    /// Everyone in the mail on this PC, plus saved contacts (<paramref name="addressBook"/>), ranked for the To, Cc and
    /// Bcc boxes (your own addresses left out).
    /// </summary>
    public async Task<ContactSuggestions> GetContactSuggestionsAsync(IEnumerable<EmailAddress>? addressBook = null,
        CancellationToken ct = default)
    {
        var own = (await _store.GetAccountsAsync(ct).ConfigureAwait(false)).Select(a => a.EmailAddress);
        var sightings = await _store.GetContactSightingsAsync(ct: ct).ConfigureAwait(false);
        return new ContactSuggestions(sightings, _clock.GetUtcNow(), own, addressBook);
    }

    /// <summary>The newest messages from or to any of <paramref name="addresses"/>, for a contact's "Recent mail".</summary>
    public Task<IReadOnlyList<MessageSummary>> GetMailWithAsync(IEnumerable<string> addresses, int limit = 20,
        CancellationToken ct = default) =>
        _store.GetMailWithAsync(addresses, limit, ct);

    /// <summary>When the newest message from any of <paramref name="addresses"/> came, or null.</summary>
    public Task<DateTimeOffset?> GetLastHeardAsync(IEnumerable<string> addresses, CancellationToken ct = default) =>
        _store.GetLastHeardAsync(addresses, ct);

    /// <summary>People the user exchanges mail with often, best first, saved or not.</summary>
    public async Task<IReadOnlyList<EmailAddress>> GetFrequentPeopleAsync(CancellationToken ct = default)
    {
        var own = (await _store.GetAccountsAsync(ct).ConfigureAwait(false)).Select(a => a.EmailAddress);
        var sightings = await _store.GetContactSightingsAsync(ct: ct).ConfigureAwait(false);
        return Contacts.FrequentPeople.Find(sightings, _clock.GetUtcNow(), own);
    }
}

/// <summary>What arrived in an Inbox since the last check, after the rules ran.</summary>
public sealed record NewMailResult(IReadOnlyList<MessageSummary> Arrived, int ChangedByRules, IReadOnlyList<string> RuleProblems)
{
    public static NewMailResult Empty { get; } = new([], 0, []);
}

public sealed record ServerSearchResult(IReadOnlyList<MessageSummary> Messages, IReadOnlyList<string> Problems);

/// <summary>How an unsubscribe went: <paramref name="Done"/> when Moth finished it; otherwise open <paramref name="WebPage"/>.</summary>
public sealed record UnsubscribeResult(UnsubscribeMethod Method, bool Done, Uri? WebPage);

/// <summary>A downloaded attachment.</summary>
public sealed record AttachmentData(string FileName, string ContentType, byte[] Content);
