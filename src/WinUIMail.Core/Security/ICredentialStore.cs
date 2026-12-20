using System.Collections.Concurrent;

namespace WinUIMail.Core.Security;

/// <summary>
/// Where account secrets live: the password for password accounts, or the sign-in service's
/// refresh token for Google accounts. The WinUI app implements this over Windows Credential
/// Manager (PasswordVault); the core library never writes secrets to SQLite.
/// </summary>
public interface ICredentialStore
{
    Task<string?> GetPasswordAsync(Guid accountId, CancellationToken cancellationToken = default);
    Task SetPasswordAsync(Guid accountId, string password, CancellationToken cancellationToken = default);
    Task RemoveAsync(Guid accountId, CancellationToken cancellationToken = default);
}

/// <summary>Process-lifetime store for tests and tools.</summary>
public sealed class InMemoryCredentialStore : ICredentialStore
{
    private readonly ConcurrentDictionary<Guid, string> _passwords = new();

    public Task<string?> GetPasswordAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_passwords.TryGetValue(accountId, out var p) ? p : null);

    public Task SetPasswordAsync(Guid accountId, string password, CancellationToken cancellationToken = default)
    {
        _passwords[accountId] = password;
        return Task.CompletedTask;
    }

    public Task RemoveAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        _passwords.TryRemove(accountId, out _);
        return Task.CompletedTask;
    }
}
