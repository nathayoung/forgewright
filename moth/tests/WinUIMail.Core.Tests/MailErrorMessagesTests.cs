using WinUIMail.Core.Accounts;

namespace WinUIMail.Core.Tests;

public class MailErrorMessagesTests
{
    [Fact]
    public void Login_failure_mentions_app_passwords() =>
        Assert.Contains("app password",
            MailErrorMessages.Describe(new MailKit.Security.AuthenticationException("nope")));

    [Fact]
    public void Unknown_host_names_the_server()
    {
        var account = ProviderPresets.CreateAccount("Me", "me@gmail.com")!;
        var text = MailErrorMessages.Describe(
            new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.HostNotFound), account);
        Assert.Contains("couldn't be found", text);
        Assert.Contains("imap.gmail.com:993", text);
    }

    [Fact]
    public void Unwraps_a_single_aggregate() =>
        Assert.Equal("Cancelled.", MailErrorMessages.Describe(new AggregateException(new OperationCanceledException())));
}
