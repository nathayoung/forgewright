using WinUIMail.Core.Accounts;

namespace WinUIMail.Core.Security;

/// <summary>
/// A "Sign in with ..." service (Microsoft, Google). It runs the interactive sign-in once, then
/// hands out fresh access tokens for IMAP and SMTP without asking the user again.
/// </summary>
public interface IOAuthProvider
{
    /// <summary>Which <see cref="AuthMethod"/> this provider serves.</summary>
    AuthMethod Method { get; }

    /// <summary>
    /// Shows the provider's sign-in (a browser page or the Windows account picker) and returns who
    /// signed in. Throws <see cref="OperationCanceledException"/> if the user backs out.
    /// </summary>
    Task<OAuthSignIn> SignInAsync(CancellationToken ct = default);

    /// <summary>
    /// Returns a valid access token for <paramref name="account"/>, refreshing it if needed.
    /// <paramref name="storedSecret"/> is what <see cref="OAuthSignIn.SecretToStore"/> held at sign-in.
    /// Throws <see cref="SignInRequiredException"/> when the user has to sign in again.
    /// </summary>
    Task<OAuthToken> GetAccessTokenAsync(MailAccount account, string? storedSecret, CancellationToken ct = default);

    /// <summary>Forgets any tokens this provider holds for the account (called when the account is removed).</summary>
    Task SignOutAsync(MailAccount account, CancellationToken ct = default);
}

/// <summary>The result of an interactive sign-in.</summary>
/// <param name="EmailAddress">The mailbox address, also the IMAP/SMTP login name.</param>
/// <param name="DisplayName">The person's name, if the provider shared it.</param>
/// <param name="AccessToken">A token for the first IMAP login.</param>
/// <param name="SecretToStore">
/// Something the provider needs later to get new tokens without the user (Google: the refresh
/// token). Kept in the <see cref="ICredentialStore"/>. Null if the provider keeps its own cache.
/// </param>
/// <param name="Imap">IMAP server for this mailbox.</param>
/// <param name="Smtp">SMTP server for this mailbox.</param>
public sealed record OAuthSignIn(
    string EmailAddress,
    string? DisplayName,
    string AccessToken,
    string? SecretToStore,
    ServerEndpoint Imap,
    ServerEndpoint Smtp)
{
    // Keep tokens out of ToString.
    public override string ToString() => $"OAuthSignIn {{ EmailAddress = {EmailAddress} }}";
}

/// <summary>An access token, plus a replacement secret to store if the provider issued one.</summary>
public sealed record OAuthToken(string AccessToken, string? NewSecretToStore = null)
{
    public override string ToString() => "OAuthToken";
}
