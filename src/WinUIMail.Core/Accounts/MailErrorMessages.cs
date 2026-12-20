using System.Net.Sockets;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace WinUIMail.Core.Accounts;

/// <summary>Turns exceptions from IMAP/SMTP calls into short messages a user can act on.</summary>
public static class MailErrorMessages
{
    public static string Describe(Exception error, MailAccount? account = null)
    {
        var inner = error is AggregateException { InnerExceptions.Count: 1 } agg ? agg.InnerExceptions[0] : error;
        return inner switch
        {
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
