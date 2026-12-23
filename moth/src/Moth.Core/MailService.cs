using System.Runtime.ExceptionServices;
using Moth.Core.Accounts;
using Moth.Core.Model;
using Moth.Core.Security;
using Moth.Core.Sending;
using Moth.Core.Storage;
using Moth.Core.Sync;

namespace Moth.Core;

/// <summary>
/// The entry point the app uses: accounts, sync, reading, message actions and sending.
/// Reads come from the local store; actions are applied on the server first, then locally.
/// Actions on messages share a connection per account that stays open a while; everything else opens its own.
/// </summary>
public sealed partial class MailService
{
    private readonly MailStore _store;
    private readonly ICredentialStore _credentials;
    private readonly IImapSessionFactory _imap;
    private readonly IMailSender _sender;
    private readonly MailSyncEngine _sync;
    private readonly TimeProvider _clock;
    private readonly WarmConnections _warm;
    private readonly Dictionary<AuthMethod, IOAuthProvider> _oauth;

    /// <summary>Set <paramref name="oauthProviders"/> to the "Sign in with ..." services (Microsoft, Google) the app has set up.</summary>
    public MailService(MailStore store, ICredentialStore credentials, IImapSessionFactory? imap = null,
        IMailSender? sender = null, SyncOptions? syncOptions = null, IEnumerable<IOAuthProvider>? oauthProviders = null)
    {
        _oauth = (oauthProviders ?? []).ToDictionary(p => p.Method);
        _store = store;
        _credentials = credentials;
        _imap = imap ?? new MailKitImapSessionFactory();
        _sender = sender ?? new SmtpMailSender();
        _sync = new MailSyncEngine(store, syncOptions);
        _clock = syncOptions?.Clock ?? TimeProvider.System;
        _warm = new WarmConnections(ConnectAsync, _clock);
    }

    public MailStore Store => _store;

    /// <summary>True if the app has a "Sign in with ..." service for <paramref name="method"/>.</summary>
    public bool CanSignInWith(AuthMethod method) => _oauth.ContainsKey(method);

    // ---------------------------------------------------------------- accounts

    /// <summary>
    /// Checks the IMAP login, then saves the account and its password.
    /// Throws (MailKit's AuthenticationException, socket errors, etc.) if the server rejects it.
    /// </summary>
    public async Task<MailAccount> AddAccountAsync(MailAccount account, string password, CancellationToken ct = default)
    {
        account.Validate();
        if (account.Auth != AuthMethod.Password)
            throw new ArgumentException("Use SignInAsync for accounts that sign in with Microsoft or Google.");
        await using (await _imap.ConnectAsync(account, MailCredential.Password(password), ct).ConfigureAwait(false)) { }
        await _store.SaveAccountAsync(account, ct).ConfigureAwait(false);
        await _credentials.SetPasswordAsync(account.Id, password, ct).ConfigureAwait(false);
        return account;
    }

    /// <summary>
    /// Runs "Sign in with Microsoft/Google", checks the IMAP login with the new token, and saves the
    /// account. If that mailbox was already added with the same sign-in, this refreshes its sign-in
    /// instead (the way to fix an account whose access expired) and returns the existing account.
    /// <paramref name="displayName"/> is the name to send mail as; null uses the name from the sign-in.
    /// </summary>
    public async Task<MailAccount> SignInAsync(AuthMethod method, string? displayName = null, CancellationToken ct = default)
    {
        var provider = RequireProvider(method);
        var signIn = await provider.SignInAsync(ct).ConfigureAwait(false);

        var existing = (await _store.GetAccountsAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(a => string.Equals(a.EmailAddress, signIn.EmailAddress, StringComparison.OrdinalIgnoreCase));
        if (existing is not null && existing.Auth != method)
            throw new InvalidOperationException(
                $"{signIn.EmailAddress} is already added with a password. Remove it first to switch to {method} sign-in.");

        var account = existing ?? new MailAccount
        {
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? signIn.DisplayName ?? signIn.EmailAddress : displayName.Trim(),
            EmailAddress = signIn.EmailAddress,
            UserName = signIn.EmailAddress,
            Imap = signIn.Imap,
            Smtp = signIn.Smtp,
            Auth = method,
        };
        account.Validate();

        await using (await _imap.ConnectAsync(account, MailCredential.OAuthToken(signIn.AccessToken), ct).ConfigureAwait(false)) { }
        if (existing is null) await _store.SaveAccountAsync(account, ct).ConfigureAwait(false);
        if (signIn.SecretToStore is { } secret)
            await _credentials.SetPasswordAsync(account.Id, secret, ct).ConfigureAwait(false);
        return account;
    }

    public async Task RemoveAccountAsync(Guid accountId, CancellationToken ct = default)
    {
        var account = await _store.GetAccountAsync(accountId, ct).ConfigureAwait(false);
        await _store.DeleteAccountAsync(accountId, ct).ConfigureAwait(false);
        await _credentials.RemoveAsync(accountId, ct).ConfigureAwait(false);
        await _warm.CloseAsync(accountId).ConfigureAwait(false);
        if (account is not null && _oauth.TryGetValue(account.Auth, out var provider))
            await provider.SignOutAsync(account, ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<MailAccount>> GetAccountsAsync(CancellationToken ct = default) => _store.GetAccountsAsync(ct);

    // -------------------------------------------------------------------- sync

    public async Task<AccountSyncResult> SyncAccountAsync(Guid accountId, IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var account = await RequireAccountAsync(accountId, ct).ConfigureAwait(false);
        await using var session = await ConnectAsync(account, ct).ConfigureAwait(false);
        return await _sync.SyncAccountAsync(account, session, progress, ct).ConfigureAwait(false);
    }

    public async Task<FolderSyncResult> SyncFolderAsync(long folderId, CancellationToken ct = default)
    {
        var folder = await RequireFolderAsync(folderId, ct).ConfigureAwait(false);
        var account = await RequireAccountAsync(folder.AccountId, ct).ConfigureAwait(false);
        await using var session = await ConnectAsync(account, ct).ConfigureAwait(false);
        return await _sync.SyncFolderAsync(folder, session, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------- reads

    public Task<IReadOnlyList<MailFolder>> GetFoldersAsync(Guid accountId, CancellationToken ct = default) =>
        _store.GetFoldersAsync(accountId, ct);

    public Task<IReadOnlyList<MessageSummary>> GetMessagesAsync(long folderId, int offset = 0, int limit = 100,
        CancellationToken ct = default) => _store.GetMessagesAsync(folderId, offset, limit, ct);

    /// <summary>The newest <paramref name="limit"/> messages of a folder that pass <paramref name="filter"/>, however old they are.</summary>
    public Task<IReadOnlyList<MessageSummary>> GetMessagesAsync(long folderId, MessageFilter filter, int limit,
        CancellationToken ct = default) => _store.GetMessagesAsync(folderId, 0, limit, ct, filter);

    /// <summary>Returns the cached body, downloading and caching it first if needed.</summary>
    public async Task<MessageBody> GetBodyAsync(long messageId, CancellationToken ct = default)
    {
        if (await _store.GetBodyAsync(messageId, ct).ConfigureAwait(false) is { } cached) return cached;

        var (summary, folder, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);
        await using var session = await ConnectAsync(account, ct).ConfigureAwait(false);
        await session.OpenFolderAsync(folder.FullName, ct).ConfigureAwait(false);
        var mime = await session.FetchMessageAsync(summary.Uid, ct).ConfigureAwait(false);
        var (body, preview) = MailSyncEngine.ToBody(messageId, mime);
        await _store.SaveBodyAsync(body, preview, ct).ConfigureAwait(false);
        return body;
    }

    /// <summary>
    /// Writes the whole message, exactly as the server has it (headers, body, attachments), to
    /// <paramref name="destination"/> as an .eml file that Windows, Outlook and other mail apps can open.
    /// </summary>
    public async Task SaveMessageAsync(long messageId, Stream destination, CancellationToken ct = default)
    {
        var (summary, folder, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);
        await using var session = await ConnectAsync(account, ct).ConfigureAwait(false);
        await session.OpenFolderAsync(folder.FullName, ct).ConfigureAwait(false);
        var mime = await session.FetchMessageAsync(summary.Uid, ct).ConfigureAwait(false);
        await mime.WriteToAsync(destination, ct).ConfigureAwait(false);
    }

    /// <summary>A file name for <see cref="SaveMessageAsync"/>: the subject, made safe for Windows, plus ".eml".</summary>
    public static string SuggestedFileName(string? subject)
    {
        var invalid = new HashSet<char>(Path.GetInvalidFileNameChars().Concat("<>:\"/\\|?*"));
        var name = new string((subject ?? string.Empty).Select(c => invalid.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray());
        name = string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim('.', ' ');
        if (name.Length > 80) name = name[..80].TrimEnd('.', ' ');
        // Windows reserves a few device names (CON, NUL, COM1...) whatever the extension.
        if (name.Length == 0 || IsReservedName(name)) name = "Message" + (name.Length == 0 ? "" : " " + name);
        return name + ".eml";
    }

    private static bool IsReservedName(string name) =>
        name.ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL" ||
        (name.Length == 4 && (name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
                              name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && char.IsAsciiDigit(name[3]));

    // ----------------------------------------------------------------- actions

    public Task SetReadAsync(long messageId, bool read, CancellationToken ct = default) =>
        SetFlagAsync([messageId], MessageFlags.Seen, read, ct);

    /// <summary>Marks several messages read or unread, with one server command per folder.</summary>
    public Task SetReadAsync(IReadOnlyCollection<long> messageIds, bool read, CancellationToken ct = default) =>
        SetFlagAsync(messageIds, MessageFlags.Seen, read, ct);

    public Task SetFlaggedAsync(long messageId, bool flagged, CancellationToken ct = default) =>
        SetFlagAsync([messageId], MessageFlags.Flagged, flagged, ct);

    /// <summary>Flags or unflags several messages, with one server command per folder.</summary>
    public Task SetFlaggedAsync(IReadOnlyCollection<long> messageIds, bool flagged, CancellationToken ct = default) =>
        SetFlagAsync(messageIds, MessageFlags.Flagged, flagged, ct);

    private Task SetFlagAsync(IReadOnlyCollection<long> messageIds, MessageFlags flag, bool on, CancellationToken ct) =>
        ForEachFolderAsync(messageIds, async (messages, folder, account) =>
        {
            var uids = messages.Select(m => m.Uid).ToList();
            await _warm.RunAsync(account, folder.FullName, async session =>
            {
                if (on) await session.AddFlagsAsync(uids, flag, ct).ConfigureAwait(false);
                else await session.RemoveFlagsAsync(uids, flag, ct).ConfigureAwait(false);
                await _store.ChangeFlagAsync(folder.Id, uids, flag, on, ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }, ct);

    /// <summary>
    /// Runs <paramref name="work"/> once per folder the messages are in. A folder that fails doesn't stop the others;
    /// the first problem is thrown at the end. Messages gone from this PC meanwhile are skipped, unless all are gone.
    /// </summary>
    private async Task ForEachFolderAsync(IReadOnlyCollection<long> messageIds,
        Func<IReadOnlyList<MessageSummary>, MailFolder, MailAccount, Task> work, CancellationToken ct)
    {
        if (messageIds.Count == 0) return;
        var messages = new List<MessageSummary>();
        foreach (var id in messageIds.Distinct())
            if (await _store.GetMessageAsync(id, ct).ConfigureAwait(false) is { } message) messages.Add(message);
        if (messages.Count == 0) throw new KeyNotFoundException($"Message {messageIds.First()} not found.");

        ExceptionDispatchInfo? problem = null;
        foreach (var group in messages.GroupBy(m => m.FolderId))
        {
            try
            {
                var folder = await RequireFolderAsync(group.Key, ct).ConfigureAwait(false);
                var account = await RequireAccountAsync(folder.AccountId, ct).ConfigureAwait(false);
                await work([.. group], folder, account).ConfigureAwait(false);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                problem ??= ExceptionDispatchInfo.Capture(ex);
            }
        }

        problem?.Throw();
    }

    /// <summary>
    /// Moves a folder, with everything inside it, into <paramref name="newParentFolderId"/>, or to the
    /// top level of its account when that is null. The move happens on the server (IMAP RENAME), so
    /// other mail apps see it too. Check <see cref="MailFolder.CanMoveTo(MailFolder?, IEnumerable{MailFolder})"/> first.
    /// </summary>
    public async Task MoveFolderAsync(long folderId, long? newParentFolderId, CancellationToken ct = default)
    {
        var folder = await RequireFolderAsync(folderId, ct).ConfigureAwait(false);
        var parent = newParentFolderId is { } pid ? await RequireFolderAsync(pid, ct).ConfigureAwait(false) : null;
        var accountFolders = await _store.GetFoldersAsync(folder.AccountId, ct).ConfigureAwait(false);
        if (!folder.CanMoveTo(parent, accountFolders))
            throw new InvalidOperationException($"\"{folder.DisplayName}\" can't be moved there.");
        var account = await RequireAccountAsync(folder.AccountId, ct).ConfigureAwait(false);

        await using var session = await ConnectAsync(account, ct).ConfigureAwait(false);
        var newFullName = await session.RenameFolderAsync(folder.FullName, parent?.FullName, ct).ConfigureAwait(false);
        await _store.RenameFolderTreeAsync(account.Id, folder.FullName, newFullName, folder.Delimiter!.Value, ct)
            .ConfigureAwait(false);
        // Pick up anything else the server changed, such as an empty parent folder it removed.
        await _sync.SyncFoldersAsync(account, session, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Moves a message to another folder of the same account. <paramref name="undo"/> gets what
    /// <see cref="UndoMovesAsync"/> needs to bring it back, if it can be.
    /// </summary>
    public Task MoveAsync(long messageId, long destinationFolderId, ICollection<MovedMessage>? undo = null, CancellationToken ct = default) =>
        MoveAsync([messageId], destinationFolderId, undo, ct);

    /// <summary>Moves several messages, with one server command per folder they are in.</summary>
    public async Task MoveAsync(IReadOnlyCollection<long> messageIds, long destinationFolderId, ICollection<MovedMessage>? undo = null,
        CancellationToken ct = default)
    {
        var dest = await RequireFolderAsync(destinationFolderId, ct).ConfigureAwait(false);
        await ForEachFolderAsync(messageIds, (messages, folder, account) => MoveAsync(messages, folder, account, dest, undo, ct), ct)
            .ConfigureAwait(false);
    }

    private async Task MoveAsync(IReadOnlyList<MessageSummary> messages, MailFolder folder, MailAccount account, MailFolder dest,
        ICollection<MovedMessage>? undo, CancellationToken ct)
    {
        if (dest.AccountId != account.Id) throw new InvalidOperationException("Cannot move between accounts.");
        if (dest.Id == folder.Id) return;

        var uids = messages.Select(m => m.Uid).ToList();
        await _warm.RunAsync(account, folder.FullName, session => session.MoveAsync(uids, dest.FullName, ct), ct).ConfigureAwait(false);
        // The new UIDs in the destination are picked up by its next sync.
        await _store.DeleteMessagesAsync(folder.Id, uids, ct).ConfigureAwait(false);
        foreach (var message in messages)
            if (message.MessageId is { Length: > 0 } id) undo?.Add(new MovedMessage(folder.Id, dest.Id, id));
    }

    /// <summary>
    /// Moves a message to Trash, or deletes it for good if it is already in Trash or there is none (then
    /// <paramref name="undo"/> gets nothing).
    /// </summary>
    public Task DeleteAsync(long messageId, ICollection<MovedMessage>? undo = null, CancellationToken ct = default) =>
        DeleteAsync([messageId], undo, ct);

    /// <summary>Deletes several messages the same way, with one server command per folder they are in.</summary>
    public Task DeleteAsync(IReadOnlyCollection<long> messageIds, ICollection<MovedMessage>? undo = null, CancellationToken ct = default) =>
        ForEachFolderAsync(messageIds, async (messages, folder, account) =>
        {
            var trash = await FindFolderAsync(account.Id, FolderRole.Trash, ct).ConfigureAwait(false);
            if (trash is not null && trash.Id != folder.Id)
            {
                await MoveAsync(messages, folder, account, trash, undo, ct).ConfigureAwait(false);
                return;
            }

            var uids = messages.Select(m => m.Uid).ToList();
            await _warm.RunAsync(account, folder.FullName, session => session.DeleteAsync(uids, ct), ct).ConfigureAwait(false);
            await _store.DeleteMessagesAsync(folder.Id, uids, ct).ConfigureAwait(false);
        }, ct);

    // ----------------------------------------------------------------- sending

    /// <summary>
    /// Sends a message over SMTP. Most providers (Gmail, iCloud, Fastmail) file a copy in Sent
    /// themselves; the next sync of the Sent folder picks it up.
    /// </summary>
    /// <summary>
    /// Sends a message written in the new mail window, then files it: a copy goes into the account's Sent folder
    /// (unless the provider does that itself), and the message it answers is marked answered. Returns a problem with
    /// the filing, if any; the mail itself was sent when this returns. Throws if sending failed.
    /// </summary>
    public async Task<string?> SendAndFileAsync(Guid accountId, OutgoingMessage message, ComposeKind kind = ComposeKind.New,
        long? originalMessageId = null, CancellationToken ct = default)
    {
        var account = await RequireAccountAsync(accountId, ct).ConfigureAwait(false);
        return await SendMimeAndFileAsync(account, message.ToMimeMessage(account, _clock), kind, originalMessageId, ct)
            .ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ outbox

    /// <summary>
    /// Puts a finished message in the Outbox, to go out at <paramref name="sendAt"/> (a few seconds from now for undo
    /// send, later for Send later). <see cref="SendDueAsync"/> sends it. Returns its Outbox id.
    /// </summary>
    public async Task<long> QueueAsync(Guid accountId, OutgoingMessage message, DateTimeOffset sendAt,
        ComposeKind kind = ComposeKind.New, long? originalMessageId = null, CancellationToken ct = default)
    {
        var account = await RequireAccountAsync(accountId, ct).ConfigureAwait(false);
        var mime = message.ToMimeMessage(account, _clock);
        using var bytes = new MemoryStream();
        await mime.WriteToAsync(bytes, ct).ConfigureAwait(false);
        return await _store.AddToOutboxAsync(new OutboxItem
        {
            AccountId = account.Id,
            Mime = bytes.ToArray(),
            SendAtUtc = sendAt.ToUniversalTime(),
            Kind = kind,
            OriginalMessageId = originalMessageId,
            CreatedUtc = _clock.GetUtcNow(),
        }, ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<OutboxItem>> GetOutboxAsync(CancellationToken ct = default) => _store.GetOutboxAsync(ct);

    /// <summary>
    /// Takes a message out of the Outbox before it goes (Undo, or Edit), returning it so it can be opened again in the
    /// new mail window. Null when it has already been sent.
    /// </summary>
    public async Task<OutboxItem?> TakeBackAsync(long outboxId, CancellationToken ct = default)
    {
        var item = (await _store.GetOutboxAsync(ct).ConfigureAwait(false)).FirstOrDefault(i => i.Id == outboxId);
        if (item is null) return null;
        lock (_sending)
        {
            // Claimed like a send, so a sending pass that starts now skips it.
            if (!_sending.Add(outboxId)) return null;
        }

        try
        {
            return await _store.RemoveFromOutboxAsync(outboxId, ct).ConfigureAwait(false) ? item : null;
        }
        finally
        {
            lock (_sending) _sending.Remove(outboxId);
        }
    }

    /// <summary>Moves a waiting message's send time (Send now = now).</summary>
    public Task RescheduleAsync(long outboxId, DateTimeOffset sendAt, CancellationToken ct = default) =>
        _store.SetOutboxSendAtAsync(outboxId, sendAt.ToUniversalTime(), ct);

    /// <summary>Outbox items being sent right now, which can no longer be taken back.</summary>
    private readonly HashSet<long> _sending = [];

    /// <summary>
    /// Sends every Outbox message whose time has come (up to <paramref name="until"/>, default now). A message that
    /// can't go (offline, sign-in expired) stays with its error, and is tried again on the next call.
    /// </summary>
    public async Task<IReadOnlyList<OutboxResult>> SendDueAsync(DateTimeOffset? until = null, CancellationToken ct = default)
    {
        var limit = (until ?? _clock.GetUtcNow()).ToUniversalTime();
        var results = new List<OutboxResult>();
        foreach (var item in await _store.GetOutboxAsync(ct).ConfigureAwait(false))
        {
            if (item.SendAtUtc > limit) break;
            lock (_sending)
            {
                if (!_sending.Add(item.Id)) continue;
            }

            try
            {
                var account = await RequireAccountAsync(item.AccountId, ct).ConfigureAwait(false);
                string? problem;
                try
                {
                    problem = await SendMimeAndFileAsync(account, item.ToMimeMessage(), item.Kind, item.OriginalMessageId, ct,
                        afterSend: () => _store.RemoveFromOutboxAsync(item.Id, ct)).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var error = MailErrorMessages.Describe(ex);
                    await _store.SetOutboxErrorAsync(item.Id, error, ct).ConfigureAwait(false);
                    results.Add(new OutboxResult(item, Sent: false, error));
                    continue;
                }

                results.Add(new OutboxResult(item, Sent: true, problem));
            }
            finally
            {
                lock (_sending) _sending.Remove(item.Id);
            }
        }

        return results;
    }

    /// <summary>Sends, then files the sent message (Sent copy, draft removed, original marked answered).</summary>
    private async Task<string?> SendMimeAndFileAsync(MailAccount account, MimeKit.MimeMessage mime, ComposeKind kind,
        long? originalMessageId, CancellationToken ct, Func<Task>? afterSend = null)
    {
        var credential = await GetCredentialAsync(account, ct).ConfigureAwait(false);
        await _sender.SendAsync(account, credential, mime, ct).ConfigureAwait(false);
        if (afterSend is not null) await afterSend().ConfigureAwait(false);

        // Sent: from here on nothing may throw, or the window would offer to send it again.
        try
        {
            var saveCopy = !ProviderPresets.ServerSavesSentMail(account);
            var sent = saveCopy
                ? (await _store.GetFoldersAsync(account.Id, ct).ConfigureAwait(false)).FirstOrDefault(f => f.Role == FolderRole.Sent)
                : null;
            var answered = kind is ComposeKind.Reply or ComposeKind.ReplyAll && originalMessageId is { } id
                ? await _store.GetMessageAsync(id, ct).ConfigureAwait(false)
                : null;
            var answeredFolder = answered is null ? null : await _store.GetFolderAsync(answered.FolderId, ct).ConfigureAwait(false);
            var noSentFolder = saveCopy && sent is null;

            await using var session = await ConnectAsync(account, ct).ConfigureAwait(false);
            if (sent is not null)
            {
                // The SMTP client leaves the Bcc header out of what it sends; the saved copy keeps it, so you can see who got it.
                await session.AppendAsync(sent.FullName, mime, MessageFlags.Seen, ct).ConfigureAwait(false);
            }

            // The draft of this message (same Message-ID), if one was saved.
            if (await FindFolderAsync(account.Id, FolderRole.Drafts, ct).ConfigureAwait(false) is { } drafts)
            {
                await session.OpenFolderAsync(drafts.FullName, ct).ConfigureAwait(false);
                var draftUids = await session.FindByMessageIdAsync(mime.MessageId!, ct).ConfigureAwait(false);
                if (draftUids.Count > 0) await session.DeleteAsync(draftUids, ct).ConfigureAwait(false);
            }

            if (answered is not null && answeredFolder is not null && answeredFolder.AccountId == account.Id)
            {
                await session.OpenFolderAsync(answeredFolder.FullName, ct).ConfigureAwait(false);
                await session.AddFlagsAsync([answered.Uid], MessageFlags.Answered, ct).ConfigureAwait(false);
                await _store.UpdateFlagsAsync(answeredFolder.Id,
                    new Dictionary<uint, MessageFlags> { [answered.Uid] = answered.Flags | MessageFlags.Answered }, ct).ConfigureAwait(false);
            }

            return noSentFolder ? "Sent. This account has no Sent folder, so no copy was kept." : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return $"Sent, but a copy couldn't be put in Sent. {MailErrorMessages.Describe(ex)}";
        }
    }

    /// <summary>
    /// Saves the message as a draft in the account's Drafts folder on the server (so other mail apps see it too),
    /// replacing the copy saved before with the same Message-ID. Throws when the account has no Drafts folder.
    /// </summary>
    public async Task SaveDraftAsync(Guid accountId, OutgoingMessage message, CancellationToken ct = default)
    {
        var account = await RequireAccountAsync(accountId, ct).ConfigureAwait(false);
        var drafts = await FindFolderAsync(account.Id, FolderRole.Drafts, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("This account has no Drafts folder, so drafts can't be saved.");
        var mime = message.ToMimeMessage(account, _clock, requireRecipients: false);

        await using (var session = await ConnectAsync(account, ct).ConfigureAwait(false))
        {
            await session.OpenFolderAsync(drafts.FullName, ct).ConfigureAwait(false);
            var older = await session.FindByMessageIdAsync(mime.MessageId!, ct).ConfigureAwait(false);
            await session.AppendAsync(drafts.FullName, mime, MessageFlags.Draft | MessageFlags.Seen, ct).ConfigureAwait(false);
            if (older.Count > 0) await session.DeleteAsync(older, ct).ConfigureAwait(false);
        }

        await SyncFolderAsync(drafts.Id, ct).ConfigureAwait(false);
    }

    /// <summary>Removes the saved draft with this Message-ID, if any (after sending, or when the person discards it).</summary>
    public async Task DeleteDraftAsync(Guid accountId, string messageId, CancellationToken ct = default)
    {
        var account = await RequireAccountAsync(accountId, ct).ConfigureAwait(false);
        if (await FindFolderAsync(account.Id, FolderRole.Drafts, ct).ConfigureAwait(false) is not { } drafts) return;
        await using (var session = await ConnectAsync(account, ct).ConfigureAwait(false))
        {
            await session.OpenFolderAsync(drafts.FullName, ct).ConfigureAwait(false);
            var found = await session.FindByMessageIdAsync(messageId, ct).ConfigureAwait(false);
            if (found.Count == 0) return;
            await session.DeleteAsync(found, ct).ConfigureAwait(false);
        }

        await SyncFolderAsync(drafts.Id, ct).ConfigureAwait(false);
    }

    /// <summary>Reads a message in a Drafts folder back into a new mail window's starting point.</summary>
    public async Task<ComposeStart> OpenDraftAsync(long messageId, CancellationToken ct = default)
    {
        var (summary, folder, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);
        await using var session = await ConnectAsync(account, ct).ConfigureAwait(false);
        await session.OpenFolderAsync(folder.FullName, ct).ConfigureAwait(false);
        var mime = await session.FetchMessageAsync(summary.Uid, ct).ConfigureAwait(false);
        return Drafts.Read(mime, account.Id);
    }

    private async Task<MailFolder?> FindFolderAsync(Guid accountId, FolderRole role, CancellationToken ct) =>
        (await _store.GetFoldersAsync(accountId, ct).ConfigureAwait(false)).FirstOrDefault(f => f.Role == role);

    /// <summary>The files attached to a message (not its inline pictures), to attach again when forwarding it.</summary>
    public async Task<IReadOnlyList<OutgoingAttachment>> GetAttachmentsAsync(long messageId, CancellationToken ct = default)
    {
        var (summary, folder, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);
        await using var session = await ConnectAsync(account, ct).ConfigureAwait(false);
        await session.OpenFolderAsync(folder.FullName, ct).ConfigureAwait(false);
        var mime = await session.FetchMessageAsync(summary.Uid, ct).ConfigureAwait(false);
        var list = new List<OutgoingAttachment>();
        foreach (var part in mime.Attachments.OfType<MimeKit.MimePart>())
        {
            if (part.Content is null) continue;
            using var data = new MemoryStream();
            await part.Content.DecodeToAsync(data, ct).ConfigureAwait(false);
            list.Add(new OutgoingAttachment(part.FileName ?? "attachment", part.ContentType.MimeType, data.ToArray()));
        }

        return list;
    }

    public async Task SendAsync(Guid accountId, OutgoingMessage message, CancellationToken ct = default)
    {
        var account = await RequireAccountAsync(accountId, ct).ConfigureAwait(false);
        var credential = await GetCredentialAsync(account, ct).ConfigureAwait(false);
        await _sender.SendAsync(account, credential, message.ToMimeMessage(account, _clock), ct).ConfigureAwait(false);
    }

    // ----------------------------------------------------------------- helpers

    private async Task<IImapSession> ConnectAsync(MailAccount account, CancellationToken ct) =>
        await _imap.ConnectAsync(account, await GetCredentialAsync(account, ct).ConfigureAwait(false), ct).ConfigureAwait(false);

    /// <summary>The saved password, or a fresh access token from the account's sign-in service.</summary>
    private async Task<MailCredential> GetCredentialAsync(MailAccount account, CancellationToken ct)
    {
        var stored = await _credentials.GetPasswordAsync(account.Id, ct).ConfigureAwait(false);
        if (account.Auth == AuthMethod.Password)
            return MailCredential.Password(stored ?? throw new SignInRequiredException("Moth needs you to sign in to this account again."));

        var token = await RequireProvider(account.Auth).GetAccessTokenAsync(account, stored, ct).ConfigureAwait(false);
        if (token.NewSecretToStore is { } replacement && replacement != stored)
            await _credentials.SetPasswordAsync(account.Id, replacement, ct).ConfigureAwait(false);
        return MailCredential.OAuthToken(token.AccessToken);
    }

    private IOAuthProvider RequireProvider(AuthMethod method) =>
        _oauth.TryGetValue(method, out var p)
            ? p
            : throw new SignInRequiredException($"{method} sign-in isn't set up in this copy of the app.");

    private async Task<MailAccount> RequireAccountAsync(Guid id, CancellationToken ct) =>
        await _store.GetAccountAsync(id, ct).ConfigureAwait(false)
        ?? throw new KeyNotFoundException($"Account {id} not found.");

    private async Task<MailFolder> RequireFolderAsync(long id, CancellationToken ct) =>
        await _store.GetFolderAsync(id, ct).ConfigureAwait(false)
        ?? throw new KeyNotFoundException($"Folder {id} not found.");

    private async Task<(MessageSummary, MailFolder, MailAccount)> ResolveAsync(long messageId, CancellationToken ct)
    {
        var summary = await _store.GetMessageAsync(messageId, ct).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Message {messageId} not found.");
        var folder = await RequireFolderAsync(summary.FolderId, ct).ConfigureAwait(false);
        var account = await RequireAccountAsync(folder.AccountId, ct).ConfigureAwait(false);
        return (summary, folder, account);
    }
}
