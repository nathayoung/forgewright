namespace WinUIMail.Core.Security;

/// <summary>
/// What an IMAP or SMTP login presents: either a password, or a short-lived OAuth access token
/// (sent with the XOAUTH2 mechanism that Gmail and Outlook use).
/// </summary>
public sealed class MailCredential
{
    private MailCredential(string secret, bool isOAuthToken)
    {
        Secret = secret;
        IsOAuthToken = isOAuthToken;
    }

    /// <summary>The password or access token.</summary>
    public string Secret { get; }

    /// <summary>True for an OAuth access token, false for a password.</summary>
    public bool IsOAuthToken { get; }

    public static MailCredential Password(string password) => new(password, false);

    public static MailCredential OAuthToken(string accessToken) => new(accessToken, true);

    // Never print the secret, so it can't end up in a log or crash report.
    public override string ToString() => IsOAuthToken ? "OAuth access token" : "Password";
}

/// <summary>Thrown when a signed-in account's access has expired or was revoked and the user must sign in again.</summary>
public sealed class SignInRequiredException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Thrown when the user didn't finish an interactive sign-in in time.</summary>
public sealed class SignInTimeoutException(string message) : TimeoutException(message);
