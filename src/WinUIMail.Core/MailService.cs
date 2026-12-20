using WinUIMail.Core.Accounts;
using WinUIMail.Core.Model;
using WinUIMail.Core.Security;
using WinUIMail.Core.Sending;
using WinUIMail.Core.Storage;
using WinUIMail.Core.Sync;

namespace WinUIMail.Core;

/// <summary>
/// The entry point the app uses: accounts, sync, reading, message actions and sending.
/// Reads come from the local store; actions are applied on the server first, then locally.
/// Each server operation opens its own IMAP session.
/// </summary>
public sealed class MailService
{
    private readonly MailStore _store;
    private readonly ICredentialStore _credentials;
    private readonly IImapSessionFactory _imap;
    private readonly IMailSender _sender;
    private readonly MailSyncEngine _sync;
    private readonly TimeProvider _clock;

    public MailService(MailStore store, ICredentialStore credentials, IImapSessionFactory? imap = null,
        IMailSender? sender = null, SyncOptions? syncOptions = null)
    {
        _store = store;
        _credentials = credentials;
        _imap = imap ?? new MailKitImapSessionFactory();
        _sender = sender ?? new SmtpMailSender();
        _sync = new MailSyncEngine(store, syncOptions);
        _clock = syncOptions?.Clock ?? TimeProvider.System;
    }

    public MailStore Store => _store;

    // ---------------------------------------------------------------- accounts

    /// <summary>
    /// Checks the IMAP login, then saves the account and its password.
    /// Throws (MailKit's AuthenticationException, socket errors, etc.) if the server rejects it.
    /// </summary>
    public async Task<MailAccount> AddAccountAsync(MailAccount account, string password, CancellationToken ct = default)
    {
        account.Validate();
        await using (await _imap.ConnectAsync(account, password, ct).ConfigureAwait(false)) { }
        await _store.SaveAccountAsync(account, ct).ConfigureAwait(false);
        await _credentials.SetPasswordAsync(account.Id, password, ct).ConfigureAwait(false);
        return account;
    }

    public async Task RemoveAccountAsync(Guid accountId, CancellationToken ct = default)
    {
        await _store.DeleteAccountAsync(accountId, ct).ConfigureAwait(false);
        await _credentials.RemoveAsync(accountId, ct).ConfigureAwait(false);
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

    // ----------------------------------------------------------------- actions

    public Task SetReadAsync(long messageId, bool read, CancellationToken ct = default) =>
        SetFlagAsync(messageId, MessageFlags.Seen, read, ct);

    public Task SetFlaggedAsync(long messageId, bool flagged, CancellationToken ct = default) =>
        SetFlagAsync(messageId, MessageFlags.Flagged, flagged, ct);

    private async Task SetFlagAsync(long messageId, MessageFlags flag, bool on, CancellationToken ct)
    {
        var (summary, folder, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);
        await using (var session = await ConnectAsync(account, ct).ConfigureAwait(false))
        {
            await session.OpenFolderAsync(folder.FullName, ct).ConfigureAwait(false);
            if (on) await session.AddFlagsAsync([summary.Uid], flag, ct).ConfigureAwait(false);
            else await session.RemoveFlagsAsync([summary.Uid], flag, ct).ConfigureAwait(false);
        }
        var flags = on ? summary.Flags | flag : summary.Flags & ~flag;
        await _store.UpdateFlagsAsync(folder.Id, new Dictionary<uint, MessageFlags> { [summary.Uid] = flags }, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Moves a message to another folder of the same account.</summary>
    public async Task MoveAsync(long messageId, long destinationFolderId, CancellationToken ct = default)
    {
        var (summary, folder, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);
        var dest = await RequireFolderAsync(destinationFolderId, ct).ConfigureAwait(false);
        if (dest.AccountId != account.Id) throw new InvalidOperationException("Cannot move between accounts.");
        if (dest.Id == folder.Id) return;

        await using (var session = await ConnectAsync(account, ct).ConfigureAwait(false))
        {
            await session.OpenFolderAsync(folder.FullName, ct).ConfigureAwait(false);
            await session.MoveAsync([summary.Uid], dest.FullName, ct).ConfigureAwait(false);
        }
        // The new UID in the destination is picked up by its next sync.
        await _store.DeleteMessagesAsync(folder.Id, [summary.Uid], ct).ConfigureAwait(false);
    }

    /// <summary>Moves a message to Trash, or deletes it for good if it is already in Trash or there is none.</summary>
    public async Task DeleteAsync(long messageId, CancellationToken ct = default)
    {
        var (summary, folder, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);
        var trash = (await _store.GetFoldersAsync(account.Id, ct).ConfigureAwait(false))
            .FirstOrDefault(f => f.Role == FolderRole.Trash);
        if (trash is not null && trash.Id != folder.Id)
        {
            await MoveAsync(messageId, trash.Id, ct).ConfigureAwait(false);
            return;
        }

        await using (var session = await ConnectAsync(account, ct).ConfigureAwait(false))
        {
            await session.OpenFolderAsync(folder.FullName, ct).ConfigureAwait(false);
            await session.DeleteAsync([summary.Uid], ct).ConfigureAwait(false);
        }
        await _store.DeleteMessagesAsync(folder.Id, [summary.Uid], ct).ConfigureAwait(false);
    }

    // ----------------------------------------------------------------- sending

    /// <summary>
    /// Sends a message over SMTP. Most providers (Gmail, iCloud, Fastmail) file a copy in Sent
    /// themselves; the next sync of the Sent folder picks it up.
    /// </summary>
    public async Task SendAsync(Guid accountId, OutgoingMessage message, CancellationToken ct = default)
    {
        var account = await RequireAccountAsync(accountId, ct).ConfigureAwait(false);
        var password = await RequirePasswordAsync(account, ct).ConfigureAwait(false);
        await _sender.SendAsync(account, password, message.ToMimeMessage(account, _clock), ct).ConfigureAwait(false);
    }

    // ----------------------------------------------------------------- helpers

    private async Task<IImapSession> ConnectAsync(MailAccount account, CancellationToken ct) =>
        await _imap.ConnectAsync(account, await RequirePasswordAsync(account, ct).ConfigureAwait(false), ct).ConfigureAwait(false);

    private async Task<string> RequirePasswordAsync(MailAccount account, CancellationToken ct) =>
        await _credentials.GetPasswordAsync(account.Id, ct).ConfigureAwait(false)
        ?? throw new InvalidOperationException($"No saved password for {account.EmailAddress}.");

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
