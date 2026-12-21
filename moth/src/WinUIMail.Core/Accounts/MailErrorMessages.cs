using System.Net.Sockets;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;
using WinUIMail.Core.Security;

namespace WinUIMail.Core.Accounts;

/// <summary>Turns exceptions from IMAP/SMTP calls into short messages a user can act on.</summary>
public static class MailErrorMessages
{
    /// <summary>Whether signing in to the account again is the way to fix this.</summary>
    public static bool NeedsSignIn(Exception error) =>
        (error is AggregateException { InnerExceptions.Count: 1 } agg ? agg.InnerExceptions[0] : error)
            is SignInRequiredException or AuthenticationException;

    public static string Describe(Exception error, MailAccount? account = null)
    {
        var inner = error is AggregateException { InnerExceptions.Count: 1 } agg ? agg.InnerExceptions[0] : error;
        var signedIn = account is { Auth: not AuthMethod.Password };
        return inner switch
        {
            SignInRequiredException or SignInTimeoutException => inner.Message,
            OAuthErrorException oauth => $"The sign-in service refused the request: {oauth.Message}",
            _ when inner.Message.Contains("SmtpClientAuthentication is disabled", StringComparison.OrdinalIgnoreCase) =>
                "Microsoft hasn't turned on sending from other mail apps for this mailbox yet. New Outlook.com " +
                "mailboxes often start this way. Reading mail still works; send from outlook.com for now.",
            AuthenticationException when signedIn =>
                "The mail server didn't accept the sign-in. Try adding the account again to refresh it." +
                (account!.Auth == AuthMethod.Microsoft
                    ? " For work or school accounts, your admin may have turned off IMAP."
                    : " For Google Workspace accounts, your admin may have turned off IMAP."),
            AuthenticationException =>
                "The server didn't accept the user name or password. Gmail, iCloud, Yahoo and Fastmail " +
                "need an app password here, not your normal password.",
            SslHandshakeException =>
                "A secure connection couldn't be set up. Check the server name, port and security setting.",
            SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData } =>
                "The mail server name couldn't be found. Check the server settings and your internet connection." + Where(account),
            SocketException { SocketErrorCode: SocketError.TimedOut } or TimeoutException =>
                "The mail server didn't answer in time. Check the port and your internet connection." + Where(account),
            SocketException =>
                "Couldn't connect to the mail server. Check the server name, port and your internet connection." + Where(account),
            OperationCanceledException => "Cancelled.",
            ImapCommandException or ImapProtocolException or SmtpCommandException or SmtpProtocolException
                or ServiceNotConnectedException or ServiceNotAuthenticatedException or IOException =>
                $"The mail server reported a problem: {inner.Message}",
            ArgumentException => inner.Message,
            _ => $"Something went wrong: {inner.Message}",
        };
    }

    private static string Where(MailAccount? account) =>
        account is null ? "" : $" (IMAP {account.Imap.Host}:{account.Imap.Port})";
}
