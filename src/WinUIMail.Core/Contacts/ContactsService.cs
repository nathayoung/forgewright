using System.Collections.Concurrent;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Model;
using WinUIMail.Core.Online;
using WinUIMail.Core.Security;

namespace WinUIMail.Core.Contacts;

/// <summary>
/// The contacts entry point the app uses. Syncing downloads each Microsoft or Google account's contacts into the
/// <see cref="ContactStore"/>; the People page reads from the store only, so it opens instantly and works offline.
/// Changes go to the provider first and are stored once it accepted them. The "On this PC" address book
/// (<see cref="Contact.LocalBook"/>) is only in the store, for people with no online address book.
/// </summary>
public sealed class ContactsService
{
    private readonly ContactStore _store;
    private readonly ICredentialStore _credentials;
    private readonly Dictionary<AuthMethod, IFeatureAccess> _access;
    private readonly Dictionary<AuthMethod, IContactsApi> _apis;
    private readonly ConcurrentDictionary<Guid, FeatureAccountStatus> _status = new();
    private readonly SemaphoreSlim _syncLock = new(1, 1);

    /// <param name="store">Local contacts database.</param>
    /// <param name="credentials">Where the Google refresh token lives (shared with mail).</param>
    /// <param name="access">Token sources for the sign-ins the app has set up.</param>
    /// <param name="apis">For tests; defaults to Microsoft Graph and Google People.</param>
    public ContactsService(ContactStore store, ICredentialStore credentials, IEnumerable<IFeatureAccess> access,
        IEnumerable<IContactsApi>? apis = null)
    {
        _store = store;
        _credentials = credentials;
        _access = access.ToDictionary(a => a.Method);
        _apis = (apis ?? [new GraphContactsApi(), new GoogleContactsApi()]).ToDictionary(a => a.Method);
    }

    public ContactStore Store => _store;

    /// <summary>True if Moth can sync this account's contacts (it signs in with Microsoft or Google).</summary>
    public bool Supports(MailAccount account) => _access.ContainsKey(account.Auth) && _apis.ContainsKey(account.Auth);

    /// <summary>The last sync result for an account.</summary>
    public FeatureAccountStatus GetStatus(MailAccount account) =>
        _status.TryGetValue(account.Id, out var s)
            ? s
            : new FeatureAccountStatus(account.Id, account.EmailAddress,
                Supports(account) ? FeatureSyncOutcome.NotSynced : FeatureSyncOutcome.NotSupported);

    /// <summary>
    /// Syncs every account that supports contacts, and forgets contacts of accounts that aren't in
    /// <paramref name="accounts"/> any more. One account's problem never stops the others; each result is returned.
    /// </summary>
    public async Task<IReadOnlyList<FeatureAccountStatus>> SyncAllAsync(IEnumerable<MailAccount> accounts, CancellationToken ct = default)
    {
        var list = accounts.ToList();
        foreach (var id in (await _store.GetAccountIdsAsync(ct).ConfigureAwait(false)).Where(id => list.All(a => a.Id != id)))
            await _store.RemoveAccountAsync(id, ct).ConfigureAwait(false);

        var results = new List<FeatureAccountStatus>();
        foreach (var account in list) results.Add(await SyncAccountAsync(account, ct).ConfigureAwait(false));
        return results;
    }

    /// <summary>Downloads one account's contacts. Problems are reported in the result, not thrown.</summary>
    public async Task<FeatureAccountStatus> SyncAccountAsync(MailAccount account, CancellationToken ct = default)
    {
        if (!Supports(account)) return Record(account, FeatureSyncOutcome.NotSupported);

        await _syncLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var token = await GetTokenAsync(account, ct).ConfigureAwait(false);
            var contacts = await _apis[account.Auth].GetContactsAsync(token, ct).ConfigureAwait(false);
            await _store.ReplaceAccountAsync(account.Id, contacts, ct).ConfigureAwait(false);
            return Record(account, FeatureSyncOutcome.Synced);
        }
        catch (FeatureAccessRequiredException ex)
        {
            return Record(account, FeatureSyncOutcome.NeedsAccess, ex.Message);
        }
        catch (SignInRequiredException ex)
        {
            return Record(account, FeatureSyncOutcome.NeedsSignIn, ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException { CancellationToken.IsCancellationRequested: false }
                                       or System.Text.Json.JsonException or OAuthErrorException)
        {
            return Record(account, FeatureSyncOutcome.Failed, ex.Message);
        }
        finally
        {
            _syncLock.Release();
        }
    }

    /// <summary>
    /// Shows the provider's permission screen for contacts, stores any new secret, then syncs.
    /// Throws <see cref="OperationCanceledException"/> if the user backs out.
    /// </summary>
    public async Task<FeatureAccountStatus> ConnectAsync(MailAccount account, CancellationToken ct = default)
    {
        if (!_access.TryGetValue(account.Auth, out var access)) return Record(account, FeatureSyncOutcome.NotSupported);
        var secret = await access.GrantFeatureAccessAsync(account, OnlineFeature.Contacts, ct).ConfigureAwait(false);
        if (secret is not null) await _credentials.SetPasswordAsync(account.Id, secret, ct).ConfigureAwait(false);
        return await SyncAccountAsync(account, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Saves a new contact in <paramref name="account"/>'s address book (null = On this PC) and returns the stored copy.
    /// </summary>
    public async Task<Contact> CreateAsync(MailAccount? account, Contact contact, CancellationToken ct = default)
    {
        var clean = contact.Cleaned() with { Id = 0, RemoteId = null, ETag = null };
        if (clean.IsEmpty) throw new InvalidOperationException("Type a name, an email address or a phone number first.");
        if (account is null) return await _store.SaveAsync(clean with { AccountId = Contact.LocalBook }, ct).ConfigureAwait(false);

        RequireSupported(account);
        var token = await GetTokenAsync(account, ct).ConfigureAwait(false);
        var created = await _apis[account.Auth].CreateAsync(token, clean, ct).ConfigureAwait(false);
        return await _store.SaveAsync(created with { AccountId = account.Id }, ct).ConfigureAwait(false);
    }

    /// <summary>Saves changes to a contact (<paramref name="account"/> is its address book's account; null for On this PC).</summary>
    public async Task<Contact> UpdateAsync(MailAccount? account, Contact original, Contact changed, CancellationToken ct = default)
    {
        var clean = changed.Cleaned() with { Id = original.Id, AccountId = original.AccountId, RemoteId = original.RemoteId, ETag = original.ETag };
        if (clean.IsEmpty) throw new InvalidOperationException("A contact needs a name, an email address or a phone number.");
        if (original.IsLocal) return await _store.SaveAsync(clean, ct).ConfigureAwait(false);

        if (account is null || account.Id != original.AccountId)
            throw new InvalidOperationException("That contact belongs to an account that isn't in Moth any more.");
        RequireSupported(account);
        var token = await GetTokenAsync(account, ct).ConfigureAwait(false);
        var updated = await _apis[account.Auth].UpdateAsync(token, original, clean, ct).ConfigureAwait(false);
        return await _store.SaveAsync(updated with { Id = original.Id, AccountId = original.AccountId }, ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(MailAccount? account, Contact contact, CancellationToken ct = default)
    {
        if (!contact.IsLocal)
        {
            if (account is null || account.Id != contact.AccountId)
                throw new InvalidOperationException("That contact belongs to an account that isn't in Moth any more.");
            RequireSupported(account);
            var token = await GetTokenAsync(account, ct).ConfigureAwait(false);
            await _apis[account.Auth].DeleteAsync(token, contact, ct).ConfigureAwait(false);
        }
        await _store.DeleteAsync(contact.Id, ct).ConfigureAwait(false);
    }

    /// <summary>Every saved email address with its contact's name, for address suggestions.</summary>
    public async Task<IReadOnlyList<EmailAddress>> GetAddressBookAsync(CancellationToken ct = default) =>
        (await _store.GetContactsAsync(null, ct).ConfigureAwait(false)).SelectMany(c => c.MailAddresses).ToList();

    /// <summary>The contact with this email address, if any (for "Add to contacts" in a message).</summary>
    public async Task<Contact?> FindByAddressAsync(string address, CancellationToken ct = default) =>
        (await _store.GetContactsAsync(null, ct).ConfigureAwait(false))
            .FirstOrDefault(c => c.Emails.Any(e => string.Equals(e.Value, address.Trim(), StringComparison.OrdinalIgnoreCase)));

    private void RequireSupported(MailAccount account)
    {
        if (!Supports(account))
            throw new InvalidOperationException($"{account.EmailAddress} has no online address book Moth can change.");
    }

    private async Task<string> GetTokenAsync(MailAccount account, CancellationToken ct)
    {
        var stored = await _credentials.GetPasswordAsync(account.Id, ct).ConfigureAwait(false);
        return await _access[account.Auth].GetFeatureTokenAsync(account, OnlineFeature.Contacts, stored, ct).ConfigureAwait(false);
    }

    private FeatureAccountStatus Record(MailAccount account, FeatureSyncOutcome outcome, string? message = null)
    {
        var status = new FeatureAccountStatus(account.Id, account.EmailAddress, outcome, message);
        _status[account.Id] = status;
        return status;
    }
}
