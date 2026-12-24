using MimeKit;
using Moth.Core.Accounts;
using Moth.Core.Model;
using Moth.Core.Storage;

namespace Moth.Core.Sync;

/// <summary>
/// Brings the local store in line with an IMAP server, using plain UID-based sync
/// (no CONDSTORE/QRESYNC required, so it works with every server):
/// <list type="number">
/// <item>Folder list is replaced with what the server lists.</item>
/// <item>Folders whose state on the server is the same as at their last sync are left alone (see <see cref="IsUnchanged"/>).</item>
/// <item>If UIDVALIDITY changed, the folder's cache is dropped.</item>
/// <item>UIDs above the highest cached UID are fetched as new (newest N on first sync).</item>
/// <item>Cached UIDs the server no longer has are deleted locally.</item>
/// <item>Flags of the remaining cached messages are refreshed.</item>
/// </list>
/// </summary>
public sealed class MailSyncEngine
{
    private readonly MailStore _store;
    private readonly SyncOptions _options;

    public MailSyncEngine(MailStore store, SyncOptions? options = null)
    {
        _store = store;
        _options = options ?? new SyncOptions();
    }

    /// <summary>
    /// Refreshes the folder list, then syncs every selectable folder that changed, the Inbox first.
    /// <paramref name="beforeInbox"/> is awaited when the Inbox's turn comes; <paramref name="inboxDone"/> runs once it is up to date.
    /// </summary>
    public async Task<AccountSyncResult> SyncAccountAsync(MailAccount account, IImapSession session,
        IProgress<string>? progress = null, CancellationToken ct = default, Func<Task>? beforeInbox = null, Action? inboxDone = null)
    {
        var remote = await session.ListFoldersAsync(withState: true, ct).ConfigureAwait(false);
        var states = remote.Where(r => r.State is not null).ToDictionary(r => r.FullName, r => r.State!, StringComparer.Ordinal);
        var folders = await SaveFoldersAsync(account, remote, ct).ConfigureAwait(false);
        var results = new List<FolderSyncResult>();
        foreach (var folder in folders.Where(f => f.CanSelect).OrderBy(f => f.Role == FolderRole.Inbox ? 0 : 1))
        {
            ct.ThrowIfCancellationRequested();
            if (folder.Role == FolderRole.Inbox && beforeInbox is not null) await beforeInbox().ConfigureAwait(false);
            var state = states.GetValueOrDefault(folder.FullName);
            if (state is null || !IsUnchanged(folder, state))
            {
                progress?.Report(folder.FullName);
                results.Add(await SyncFolderAsync(folder, session, ct).ConfigureAwait(false));
                // The state from before the sync: if the folder changed meanwhile, the next check sees a difference.
                await _store.SetFolderRemoteStateAsync(folder.Id, state?.ToString(), ct).ConfigureAwait(false);
            }

            if (folder.Role == FolderRole.Inbox) inboxDone?.Invoke();
        }
        return new AccountSyncResult(results);
    }

    /// <summary>
    /// True when the folder needs no sync: its state is the one of the last sync, and that sync isn't too long ago for
    /// what the state can't show. The Inbox is only left alone when the state shows everything.
    /// </summary>
    private bool IsUnchanged(MailFolder folder, RemoteFolderState state)
    {
        if (folder.RemoteState != state.ToString() || folder.UidValidity != state.UidValidity || folder.LastSyncedUtc is not { } synced) return false;
        if (state.ModSeq is null && folder.Role == FolderRole.Inbox) return false;
        var age = _options.Clock.GetUtcNow() - synced;
        return age >= TimeSpan.Zero && age < (state.ModSeq is null ? _options.ThoroughCheckEvery : TimeSpan.FromDays(1));
    }

    public async Task<IReadOnlyList<MailFolder>> SyncFoldersAsync(MailAccount account, IImapSession session, CancellationToken ct = default) =>
        await SaveFoldersAsync(account, await session.ListFoldersAsync(ct: ct).ConfigureAwait(false), ct).ConfigureAwait(false);

    private async Task<IReadOnlyList<MailFolder>> SaveFoldersAsync(MailAccount account, IReadOnlyList<RemoteFolder> remote, CancellationToken ct)
    {
        var folders = remote.Where(r => !FolderRoles.IsHidden(r.FullName, r.Delimiter)).Select(r => new MailFolder
        {
            AccountId = account.Id,
            FullName = r.FullName,
            DisplayName = r.DisplayName,
            Delimiter = r.Delimiter,
            Role = r.Role,
            CanSelect = r.CanSelect,
        }).ToList();
        return await _store.ReplaceFoldersAsync(account.Id, folders, ct).ConfigureAwait(false);
    }

    public async Task<FolderSyncResult> SyncFolderAsync(MailFolder folder, IImapSession session, CancellationToken ct = default)
    {
        var status = await session.OpenFolderAsync(folder.FullName, ct).ConfigureAwait(false);

        var reset = folder.UidValidity is { } known && known != status.UidValidity;
        if (reset) await _store.ClearFolderAsync(folder.Id, ct).ConfigureAwait(false);

        var local = reset
            ? new Dictionary<uint, MessageFlags>()
            : await _store.GetUidFlagsAsync(folder.Id, ct).ConfigureAwait(false);

        var remoteUids = status.Count == 0 ? [] : await session.GetAllUidsAsync(ct).ConfigureAwait(false);
        var remoteSet = remoteUids.ToHashSet();

        // 1. Removed on the server.
        var removed = local.Keys.Where(uid => !remoteSet.Contains(uid)).ToList();
        if (removed.Count > 0) await _store.DeleteMessagesAsync(folder.Id, removed, ct).ConfigureAwait(false);

        // 2. New on the server.
        var highestLocal = local.Count == 0 ? 0u : local.Keys.Max();
        List<uint> newUids;
        if (local.Count == 0)
            newUids = remoteUids.Skip(Math.Max(0, remoteUids.Count - _options.InitialMessageWindow)).ToList();
        else
            newUids = remoteUids.Where(uid => uid > highestLocal).ToList();

        // Fetch newest first so the inbox fills from the top if sync is interrupted.
        var added = 0;
        foreach (var batch in newUids.AsEnumerable().Reverse().Chunk(_options.FetchBatchSize))
        {
            ct.ThrowIfCancellationRequested();
            var summaries = await session.FetchSummariesAsync(batch, ct).ConfigureAwait(false);
            await _store.UpsertMessagesAsync(folder.Id, summaries.Select(ToSummary), ct).ConfigureAwait(false);
            added += summaries.Count;
        }

        // 3. Flag changes on messages we already had.
        var kept = local.Keys.Where(remoteSet.Contains).Order().ToList();
        var changed = new Dictionary<uint, MessageFlags>();
        foreach (var batch in kept.Chunk(_options.FetchBatchSize * 5))
        {
            ct.ThrowIfCancellationRequested();
            var flags = await session.FetchFlagsAsync(batch, ct).ConfigureAwait(false);
            foreach (var (uid, f) in flags)
                if (local.TryGetValue(uid, out var old) && old != f) changed[uid] = f;
        }
        await _store.UpdateFlagsAsync(folder.Id, changed, ct).ConfigureAwait(false);

        await _store.SetFolderSyncStateAsync(folder.Id, status.UidValidity, _options.Clock.GetUtcNow(), ct).ConfigureAwait(false);
        return new FolderSyncResult(folder.FullName, added, removed.Count, changed.Count, reset);
    }

    internal static MessageSummary ToSummary(RemoteMessage m) => new()
    {
        Uid = m.Uid,
        MessageId = m.MessageId,
        Subject = m.Subject,
        From = m.From,
        To = m.To,
        Cc = m.Cc,
        Date = m.Date,
        Flags = m.Flags,
        Size = m.Size,
        HasAttachments = m.HasAttachments,
        InReplyTo = m.InReplyTo,
        References = m.References ?? [],
    };

    /// <summary>Turns a downloaded MIME message into a stored body plus a short preview.</summary>
    internal static (MessageBody Body, string? Preview) ToBody(long messageId, MimeMessage message, int previewLength = 200)
    {
        var attachments = message.Attachments
            .Select(a => new AttachmentInfo(
                (a as MimePart)?.FileName ?? (a as MessagePart)?.Message?.Subject ?? "attachment",
                a.ContentType.MimeType,
                a is MimePart { Content: not null } p ? EstimateDecodedSize(p) : 0))
            .ToList();
        var body = new MessageBody
        {
            MessageId = messageId,
            TextBody = message.TextBody,
            HtmlBody = Rendering.InlineImages.Embed(message.HtmlBody, message.BodyParts),
            Attachments = attachments,
            Unsubscribe = Mail.UnsubscribeInfo.Parse(message.Headers["List-Unsubscribe"], message.Headers["List-Unsubscribe-Post"]),
            InviteIcs = FindInvite(message),
        };
        return (body, Previews.Make(message.TextBody, message.HtmlBody, previewLength));
    }

    /// <summary>The text of the message's calendar invitation (a text/calendar part, or an attached .ics), if any.</summary>
    internal static string? FindInvite(MimeMessage message)
    {
        var part = message.BodyParts.OfType<TextPart>().FirstOrDefault(p => p.ContentType.IsMimeType("text", "calendar"))
                   ?? message.Attachments.OfType<MimePart>().FirstOrDefault(p =>
                       p.ContentType.IsMimeType("application", "ics") ||
                       (p.FileName?.EndsWith(".ics", StringComparison.OrdinalIgnoreCase) ?? false));
        if (part is null) return null;
        try
        {
            if (part is TextPart text) return text.Text;
            using var data = new MemoryStream();
            part.Content?.DecodeTo(data);
            return System.Text.Encoding.UTF8.GetString(data.ToArray());
        }
        catch (Exception ex) when (ex is FormatException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    private static long EstimateDecodedSize(MimePart part)
    {
        using var counter = new MimeKit.IO.MeasuringStream();
        part.Content!.DecodeTo(counter);
        return counter.Length;
    }
}
