using Windows.Security.Credentials;
using Moth.Core.Security;

namespace Moth.Services;

/// <summary>
/// Keeps account passwords in Windows Credential Manager (the PasswordVault), encrypted for the
/// signed-in Windows user. Nothing secret goes into the app's database. Entries show up under
/// Control Panel > Credential Manager > Web Credentials as "WinUIMail".
/// </summary>
public sealed class PasswordVaultCredentialStore : ICredentialStore
{
    // Moth's old internal name. Changing it would lose every saved password.
    private const string Resource = "WinUIMail";

    // HRESULT for "Element not found", thrown when the vault has no matching entry.
    private const int ElementNotFound = unchecked((int)0x80070490);

    private readonly PasswordVault _vault = new();

    public Task<string?> GetPasswordAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var credential = Find(accountId);
        if (credential is null) return Task.FromResult<string?>(null);
        credential.RetrievePassword();
        return Task.FromResult<string?>(credential.Password);
    }

    public Task SetPasswordAsync(Guid accountId, string password, CancellationToken cancellationToken = default)
    {
        if (Find(accountId) is { } existing) _vault.Remove(existing);
        _vault.Add(new PasswordCredential(Resource, accountId.ToString(), password));
        return Task.CompletedTask;
    }

    public Task RemoveAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        if (Find(accountId) is { } existing) _vault.Remove(existing);
        return Task.CompletedTask;
    }

    private PasswordCredential? Find(Guid accountId)
    {
        try
        {
            return _vault.Retrieve(Resource, accountId.ToString());
        }
        catch (Exception ex) when (ex.HResult == ElementNotFound)
        {
            return null;
        }
    }
}
