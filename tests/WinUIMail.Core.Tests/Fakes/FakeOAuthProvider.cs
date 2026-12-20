using WinUIMail.Core.Accounts;
using WinUIMail.Core.Security;

namespace WinUIMail.Core.Tests.Fakes;

/// <summary>A sign-in service that signs in whoever <see cref="NextSignIn"/> names, with no browser.</summary>
public sealed class FakeOAuthProvider(AuthMethod method) : IOAuthProvider
{
    public AuthMethod Method => method;

    public string Email { get; set; } = "me@gmail.com";
    public string? Name { get; set; } = "Me Myself";
    public string AccessToken { get; set; } = "good-token";
    public string? RefreshToken { get; set; } = "refresh-1";

    /// <summary>When set, the next token request also hands back this replacement refresh token.</summary>
    public string? RotateTo { get; set; }

    /// <summary>When true, token requests fail as if access was revoked.</summary>
    public bool Revoked { get; set; }

    public List<string?> SecretsSeen { get; } = [];
    public List<Guid> SignedOut { get; } = [];

    public Task<OAuthSignIn> SignInAsync(CancellationToken ct = default) =>
        Task.FromResult(new OAuthSignIn(Email, Name, AccessToken, RefreshToken,
            new ServerEndpoint("imap.gmail.com", 993, ConnectionSecurity.SslOnConnect),
            new ServerEndpoint("smtp.gmail.com", 465, ConnectionSecurity.SslOnConnect)));

    public Task<OAuthToken> GetAccessTokenAsync(MailAccount account, string? storedSecret, CancellationToken ct = default)
    {
        SecretsSeen.Add(storedSecret);
        if (Revoked) throw new SignInRequiredException("Sign in again.");
        return Task.FromResult(new OAuthToken(AccessToken, RotateTo));
    }

    public Task SignOutAsync(MailAccount account, CancellationToken ct = default)
    {
        SignedOut.Add(account.Id);
        return Task.CompletedTask;
    }
}
