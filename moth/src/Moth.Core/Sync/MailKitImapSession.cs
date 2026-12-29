using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MimeKit;
using Moth.Core.Accounts;
using Moth.Core.Model;
using Moth.Core.Security;

namespace Moth.Core.Sync;

/// <summary>Creates <see cref="MailKitImapSession"/>s.</summary>
public sealed class MailKitImapSessionFactory : IImapSessionFactory
{
    /// <summary>Optional hook to adjust each client before connecting (timeouts, certificate checks, logging).</summary>
    public Action<ImapClient>? ConfigureClient { get; init; }

    public async Task<IImapSession> ConnectAsync(MailAccount account, MailCredential credential, CancellationToken ct = default)
    {
        var client = new ImapClient();
        try
        {
            ConfigureClient?.Invoke(client);
            await client.ConnectAsync(account.Imap.Host, account.Imap.Port,
                MailKitMapping.ToSocketOptions(account.Imap.Security), ct).ConfigureAwait(false);
            await MailKitMapping.AuthenticateAsync(client, account, credential, ct).ConfigureAwait(false);
            return new MailKitImapSession(client);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }
}

/// <summary><see cref="IImapSession"/> over MailKit's <see cref="ImapClient"/>.</summary>
public sealed class MailKitImapSession : IImapSession
{
    private const MessageSummaryItems SummaryItems =
        MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.InternalDate |
        MessageSummaryItems.Size | MessageSummaryItems.Envelope | MessageSummaryItems.BodyStructure |
        MessageSummaryItems.References;

    private readonly ImapClient _client;
    private IMailFolder? _open;

    public MailKitImapSession(ImapClient client) => _client = client;

    private IMailFolder Open => _open ?? throw new InvalidOperationException("No folder is open.");

    public async Task<IReadOnlyList<RemoteFolder>> ListFoldersAsync(bool withState = false, CancellationToken ct = default)
    {
        if (!withState) return await ListAsync(StatusItems.None, ct).ConfigureAwait(false);
        var items = StatusItems.UidValidity | StatusItems.UidNext | StatusItems.Count | StatusItems.Unread;
        if (_client.Capabilities.Contains(ImapCapability.CondStore)) items |= StatusItems.HighestModSeq;
        try
        {
            // One command for all folders where the server can (LIST-STATUS), else one short one per folder.
            return await ListAsync(items, ct).ConfigureAwait(false);
        }
        catch (ImapCommandException)
        {
            // The server refused it for some folder. Without states every folder is synced, as before.
            return await ListAsync(StatusItems.None, ct).ConfigureAwait(false);
        }
    }

    private static RemoteFolderState? StateOf(IMailFolder folder, StatusItems asked) =>
        asked != StatusItems.None && folder.UidValidity != 0 && folder.UidNext is { } next
            ? new RemoteFolderState(folder.UidValidity, next.Id, folder.Count, folder.Unread, folder.HighestModSeq > 0 ? folder.HighestModSeq : null)
            : null;

    private async Task<IReadOnlyList<RemoteFolder>> ListAsync(StatusItems items, CancellationToken ct)
    {
        var result = new List<RemoteFolder>();

        // One LIST "" "*" per namespace returns every folder at every depth. Walking the tree level by
        // level (LIST "%") missed Gmail's "[Gmail]/..." folders (Sent Mail, All Mail, Trash...) because
        // the "[Gmail]" parent itself didn't come back, so its children were never asked for.
        var specialRoles = SpecialFolderRoles();
        foreach (var ns in _client.PersonalNamespaces)
        {
            var all = await _client.GetFoldersAsync(ns, items, subscribedOnly: false, ct).ConfigureAwait(false);
            foreach (var f in all)
            {
                if (f.Attributes.HasFlag(FolderAttributes.NonExistent) || string.IsNullOrEmpty(f.FullName)) continue;
                var canSelect = !f.Attributes.HasFlag(FolderAttributes.NoSelect);
                var role = f.Attributes.HasFlag(FolderAttributes.Inbox)
                    ? FolderRole.Inbox
                    : FolderRoles.Detect(f.Attributes, f.FullName, f.Name);
                if (role == FolderRole.Other && specialRoles.TryGetValue(f.FullName, out var special)) role = special;
                result.Add(new RemoteFolder(f.FullName, role == FolderRole.Inbox ? "Inbox" : f.Name,
                    f.DirectorySeparator == '\0' ? null : f.DirectorySeparator, role, canSelect,
                    canSelect ? StateOf(f, items) : null));
            }
        }

        // The Inbox comes first, and is there even if the server left it out of the list.
        var inbox = _client.Inbox;
        result.Insert(0, new RemoteFolder(inbox.FullName, "Inbox", inbox.DirectorySeparator == '\0' ? null : inbox.DirectorySeparator,
            FolderRole.Inbox, true, StateOf(inbox, items)));
        return result
            .GroupBy(f => f.FullName, StringComparer.Ordinal)
            .Select(g => g.First())
            .ToList();
    }

    /// <summary>
    /// Sent, Trash and so on as MailKit found them when signing in (SPECIAL-USE or Gmail's XLIST),
    /// for servers that only mark them in that answer.
    /// </summary>
    private Dictionary<string, FolderRole> SpecialFolderRoles()
    {
        var roles = new Dictionary<string, FolderRole>(StringComparer.Ordinal);
        if (!_client.Capabilities.Contains(ImapCapability.SpecialUse) && !_client.Capabilities.Contains(ImapCapability.XList))
            return roles;
        (SpecialFolder Kind, FolderRole Role)[] kinds =
        [
            (SpecialFolder.Sent, FolderRole.Sent), (SpecialFolder.Drafts, FolderRole.Drafts),
            (SpecialFolder.Trash, FolderRole.Trash), (SpecialFolder.Junk, FolderRole.Junk),
            (SpecialFolder.Archive, FolderRole.Archive), (SpecialFolder.All, FolderRole.All),
            (SpecialFolder.Flagged, FolderRole.Flagged),
        ];
        foreach (var (kind, role) in kinds)
        {
            try
            {
                if (_client.GetFolder(kind) is { } f) roles.TryAdd(f.FullName, role);
            }
            catch (NotSupportedException)
            {
                // The server doesn't mark special folders; names are used instead.
            }
        }
        return roles;
    }

    public async Task<string> RenameFolderAsync(string fullName, string? newParentFullName, CancellationToken ct = default)
    {
        var folder = await _client.GetFolderAsync(fullName, ct).ConfigureAwait(false);
        var parent = newParentFullName is null
            ? _client.GetFolder(_client.PersonalNamespaces[0])
            : await _client.GetFolderAsync(newParentFullName, ct).ConfigureAwait(false);
        if (ReferenceEquals(_open, folder)) _open = null;
        await folder.RenameAsync(parent, folder.Name, ct).ConfigureAwait(false);
        return folder.FullName;
    }

    public async Task<RemoteFolderStatus> OpenFolderAsync(string fullName, CancellationToken ct = default)
    {
        var folder = string.Equals(fullName, _client.Inbox.FullName, StringComparison.OrdinalIgnoreCase)
            ? _client.Inbox
            : await _client.GetFolderAsync(fullName, ct).ConfigureAwait(false);
        if (!folder.IsOpen || folder.Access != FolderAccess.ReadWrite)
            await folder.OpenAsync(FolderAccess.ReadWrite, ct).ConfigureAwait(false);
        _open = folder;
        return new RemoteFolderStatus(folder.UidValidity, folder.UidNext?.Id, folder.Count);
    }

    public Task CheckAsync(CancellationToken ct = default) => _client.NoOpAsync(ct);

    public async Task<IReadOnlyList<uint>> GetAllUidsAsync(CancellationToken ct = default)
    {
        var uids = await Open.SearchAsync(SearchQuery.All, ct).ConfigureAwait(false);
        return uids.Select(u => u.Id).Order().ToList();
    }

    public async Task<IReadOnlyList<RemoteMessage>> FetchSummariesAsync(IReadOnlyList<uint> uids, CancellationToken ct = default)
    {
        if (uids.Count == 0) return [];
        var summaries = await Open.FetchAsync(ToUids(uids), SummaryItems, ct).ConfigureAwait(false);
        return summaries.Select(ToRemote).ToList();
    }

    public async Task<IReadOnlyDictionary<uint, Model.MessageFlags>> FetchFlagsAsync(IReadOnlyList<uint> uids, CancellationToken ct = default)
    {
        if (uids.Count == 0) return new Dictionary<uint, Model.MessageFlags>();
        var summaries = await Open.FetchAsync(ToUids(uids), MessageSummaryItems.UniqueId | MessageSummaryItems.Flags, ct)
            .ConfigureAwait(false);
        return summaries.ToDictionary(s => s.UniqueId.Id, s => MailKitMapping.FromMailKit(s.Flags ?? MailKit.MessageFlags.None));
    }

    public Task<MimeMessage> FetchMessageAsync(uint uid, CancellationToken ct = default) =>
        Open.GetMessageAsync(new UniqueId(uid), ct);

    public async Task<MimeEntity?> FetchAttachmentAsync(uint uid, int index, IReadOnlyList<AttachmentInfo> expected, CancellationToken ct = default)
    {
        var id = new UniqueId(uid);
        var summary = (await Open.FetchAsync([id], MessageSummaryItems.UniqueId | MessageSummaryItems.BodyStructure, ct).ConfigureAwait(false))
            .FirstOrDefault(s => s.UniqueId == id);
        if (summary?.Body is not BodyPartMultipart) return null;
        var parts = summary.Attachments.ToList();
        if (parts.Count != expected.Count || parts.Any(p => p is BodyPartMessage)) return null;
        for (var i = 0; i < parts.Count; i++)
        {
            if (!parts[i].ContentType.MimeType.Equals(expected[i].ContentType, StringComparison.OrdinalIgnoreCase) || (parts[i].FileName ?? "attachment") != expected[i].FileName) return null;
        }

        return await Open.GetBodyPartAsync(id, parts[index], ct).ConfigureAwait(false);
    }

    public Task AddFlagsAsync(IReadOnlyList<uint> uids, Model.MessageFlags flags, CancellationToken ct = default) =>
        uids.Count == 0 ? Task.CompletedTask
            : Open.AddFlagsAsync(ToUids(uids), MailKitMapping.ToMailKit(flags), silent: true, ct);

    public Task RemoveFlagsAsync(IReadOnlyList<uint> uids, Model.MessageFlags flags, CancellationToken ct = default) =>
        uids.Count == 0 ? Task.CompletedTask
            : Open.RemoveFlagsAsync(ToUids(uids), MailKitMapping.ToMailKit(flags), silent: true, ct);

    public async Task MoveAsync(IReadOnlyList<uint> uids, string destinationFullName, CancellationToken ct = default)
    {
        if (uids.Count == 0) return;
        var dest = await _client.GetFolderAsync(destinationFullName, ct).ConfigureAwait(false);
        // MailKit uses UID MOVE when the server has MOVE, otherwise COPY + \Deleted + EXPUNGE.
        await Open.MoveToAsync(ToUids(uids), dest, ct).ConfigureAwait(false);
    }

    /// <summary>How long to wait between checks on servers without IDLE.</summary>
    public static TimeSpan PollInterval { get; set; } = TimeSpan.FromMinutes(1);

    public async Task<bool> WaitForChangeAsync(TimeSpan maxWait, CancellationToken ct = default)
    {
        var folder = Open;
        var changed = false;
        using var done = new CancellationTokenSource(maxWait);
        void OnChange(object? sender, EventArgs e)
        {
            changed = true;
            try
            {
                done.Cancel(); // ends IDLE so the change can be fetched
            }
            catch (ObjectDisposedException)
            {
            }
        }

        folder.CountChanged += OnChange;
        folder.MessageFlagsChanged += OnChange;
        folder.MessageExpunged += OnChange;
        try
        {
            if (_client.Capabilities.Contains(ImapCapability.Idle))
            {
                await _client.IdleAsync(done.Token, ct).ConfigureAwait(false);
            }
            else
            {
                var pause = maxWait < PollInterval ? maxWait : PollInterval;
                await Task.Delay(pause, ct).ConfigureAwait(false);
                await _client.NoOpAsync(ct).ConfigureAwait(false); // the server reports changes in its reply
            }
        }
        finally
        {
            folder.CountChanged -= OnChange;
            folder.MessageFlagsChanged -= OnChange;
            folder.MessageExpunged -= OnChange;
        }
        return changed;
    }

    public async Task CopyAsync(IReadOnlyList<uint> uids, string destinationFullName, CancellationToken ct = default)
    {
        if (uids.Count == 0) return;
        var dest = await _client.GetFolderAsync(destinationFullName, ct).ConfigureAwait(false);
        await Open.CopyToAsync(ToUids(uids), dest, ct).ConfigureAwait(false);
    }

    public async Task<string> CreateFolderAsync(string? parentFullName, string name, CancellationToken ct = default)
    {
        var parent = parentFullName is null
            ? _client.GetFolder(_client.PersonalNamespaces[0])
            : await _client.GetFolderAsync(parentFullName, ct).ConfigureAwait(false);
        var created = await parent.CreateAsync(name, isMessageFolder: true, ct).ConfigureAwait(false)
                      ?? throw new InvalidOperationException("The server didn't make the folder.");
        await created.SubscribeAsync(ct).ConfigureAwait(false);
        return created.FullName;
    }

    public async Task<string> RenameFolderInPlaceAsync(string fullName, string newName, CancellationToken ct = default)
    {
        var folder = await _client.GetFolderAsync(fullName, ct).ConfigureAwait(false);
        if (ReferenceEquals(_open, folder)) _open = null;
        if (folder.IsOpen) await folder.CloseAsync(false, ct).ConfigureAwait(false);
        var parent = folder.ParentFolder ?? _client.GetFolder(_client.PersonalNamespaces[0]);
        await folder.RenameAsync(parent, newName, ct).ConfigureAwait(false);
        return folder.FullName;
    }

    public async Task DeleteFolderAsync(string fullName, CancellationToken ct = default)
    {
        var folder = await _client.GetFolderAsync(fullName, ct).ConfigureAwait(false);
        if (ReferenceEquals(_open, folder)) _open = null;
        if (folder.IsOpen) await folder.CloseAsync(false, ct).ConfigureAwait(false);
        try
        {
            await folder.UnsubscribeAsync(ct).ConfigureAwait(false);
        }
        catch (ImapCommandException)
        {
            // Not subscribed: nothing to undo.
        }
        await folder.DeleteAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(IReadOnlyList<uint> uids, CancellationToken ct = default)
    {
        if (uids.Count == 0) return;
        var set = ToUids(uids);
        await Open.AddFlagsAsync(set, MailKit.MessageFlags.Deleted, silent: true, ct).ConfigureAwait(false);
        if (_client.Capabilities.Contains(ImapCapability.UidPlus))
            await Open.ExpungeAsync(set, ct).ConfigureAwait(false);
        else
            await Open.ExpungeAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<uint>> FindByMessageIdAsync(string messageId, CancellationToken ct = default)
    {
        var found = await Open.SearchAsync(SearchQuery.HeaderContains("Message-ID", messageId), ct).ConfigureAwait(false);
        return found.Select(u => u.Id).ToList();
    }

    public async Task AppendAsync(string folderFullName, MimeMessage message, Model.MessageFlags flags, CancellationToken ct = default)
    {
        var folder = await _client.GetFolderAsync(folderFullName, ct).ConfigureAwait(false);
        await folder.AppendAsync(new AppendRequest(message, MailKitMapping.ToMailKit(flags)), ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<uint>> SearchAsync(string text, CancellationToken ct = default)
    {
        var search = Core.Search.MailSearch.Parse(text);
        if (search.IsEmpty) return [];
        SearchQuery query;
        if (_client.Capabilities.Contains(ImapCapability.GMailExt1))
        {
            // Gmail's own search, the same as its search box (and much faster than IMAP's text search there).
            query = SearchQuery.GMailRawSearch(search.ToGmail());
        }
        else
        {
            // IMAP can't ask for attachments; the caller checks that (MailSearch.MatchesState).
            var parts = search.Words.Select(w => (SearchQuery)SearchQuery.SubjectContains(w)
                    .Or(SearchQuery.FromContains(w))
                    .Or(SearchQuery.ToContains(w))
                    .Or(SearchQuery.BodyContains(w)))
                .Concat(search.From.Select(f => (SearchQuery)SearchQuery.FromContains(f)))
                .Concat(search.To.Select(t => (SearchQuery)SearchQuery.ToContains(t).Or(SearchQuery.CcContains(t))))
                .Concat(search.Subject.Select(s => (SearchQuery)SearchQuery.SubjectContains(s)))
                .ToList();
            if (search.IsRead is { } read) parts.Add(read ? SearchQuery.Seen : SearchQuery.NotSeen);
            if (search.IsFlagged is { } flagged) parts.Add(flagged ? SearchQuery.Flagged : SearchQuery.NotFlagged);
            if (search.Before is { } before) parts.Add(SearchQuery.SentBefore(before.ToDateTime(TimeOnly.MinValue)));
            if (search.After is { } after) parts.Add(SearchQuery.SentSince(after.ToDateTime(TimeOnly.MinValue)));
            query = parts.Count == 0 ? SearchQuery.All : parts.Aggregate((a, b) => a.And(b));
        }

        var found = await Open.SearchAsync(query, ct).ConfigureAwait(false);
        return found.Select(u => u.Id).Order().ToList();
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_client.IsConnected) await _client.DisconnectAsync(quit: true).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ImapProtocolException or ImapCommandException or OperationCanceledException)
        {
            // Best effort: the connection is going away regardless.
        }
        _client.Dispose();
    }

    private static UniqueIdSet ToUids(IEnumerable<uint> uids) => new(uids.Select(u => new UniqueId(u)), SortOrder.Ascending);

    private static RemoteMessage ToRemote(IMessageSummary s)
    {
        var env = s.Envelope;
        var from = env?.From.Mailboxes.FirstOrDefault();
        return new RemoteMessage(
            s.UniqueId.Id,
            env?.MessageId,
            env?.Subject ?? "",
            from is null ? null : ToAddress(from),
            env?.To.Mailboxes.Select(ToAddress).ToList() ?? [],
            env?.Cc.Mailboxes.Select(ToAddress).ToList() ?? [],
            env?.Date ?? s.InternalDate ?? DateTimeOffset.UnixEpoch,
            MailKitMapping.FromMailKit(s.Flags ?? MailKit.MessageFlags.None),
            (long)(s.Size ?? 0),
            s.Body is not null && s.Attachments.Any(),
            Mail.MessageIds.Clean(env?.InReplyTo),
            s.References?.Select(r => r).ToList() ?? []);
    }

    private static EmailAddress ToAddress(MailboxAddress m) =>
        new(string.IsNullOrEmpty(m.Name) ? null : m.Name, m.Address);
}

internal static class MailKitMapping
{
    public static MailKit.Security.SecureSocketOptions ToSocketOptions(ConnectionSecurity s) => s switch
    {
        ConnectionSecurity.SslOnConnect => MailKit.Security.SecureSocketOptions.SslOnConnect,
        ConnectionSecurity.StartTls => MailKit.Security.SecureSocketOptions.StartTls,
        ConnectionSecurity.None => MailKit.Security.SecureSocketOptions.None,
        _ => MailKit.Security.SecureSocketOptions.Auto,
    };

    /// <summary>Logs in with a password, or with an OAuth access token over SASL XOAUTH2 (Gmail, Outlook).</summary>
    public static Task AuthenticateAsync(MailKit.MailService client, Accounts.MailAccount account, MailCredential credential,
        CancellationToken ct) =>
        credential.IsOAuthToken
            ? client.AuthenticateAsync(new MailKit.Security.SaslMechanismOAuth2(account.UserName, credential.Secret), ct)
            : client.AuthenticateAsync(account.UserName, credential.Secret, ct);

    public static Model.MessageFlags FromMailKit(MailKit.MessageFlags f)
    {
        var r = Model.MessageFlags.None;
        if (f.HasFlag(MailKit.MessageFlags.Seen)) r |= Model.MessageFlags.Seen;
        if (f.HasFlag(MailKit.MessageFlags.Answered)) r |= Model.MessageFlags.Answered;
        if (f.HasFlag(MailKit.MessageFlags.Flagged)) r |= Model.MessageFlags.Flagged;
        if (f.HasFlag(MailKit.MessageFlags.Deleted)) r |= Model.MessageFlags.Deleted;
        if (f.HasFlag(MailKit.MessageFlags.Draft)) r |= Model.MessageFlags.Draft;
        return r;
    }

    public static MailKit.MessageFlags ToMailKit(Model.MessageFlags f)
    {
        var r = MailKit.MessageFlags.None;
        if (f.HasFlag(Model.MessageFlags.Seen)) r |= MailKit.MessageFlags.Seen;
        if (f.HasFlag(Model.MessageFlags.Answered)) r |= MailKit.MessageFlags.Answered;
        if (f.HasFlag(Model.MessageFlags.Flagged)) r |= MailKit.MessageFlags.Flagged;
        if (f.HasFlag(Model.MessageFlags.Deleted)) r |= MailKit.MessageFlags.Deleted;
        if (f.HasFlag(Model.MessageFlags.Draft)) r |= MailKit.MessageFlags.Draft;
        return r;
    }
}
