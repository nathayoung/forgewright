using WinUIMail.Core.Accounts;

namespace WinUIMail.Core.Tests;

public class ProviderGuessTests
{
    [Fact]
    public void Guesses_imap_and_smtp_hosts_from_the_domain()
    {
        var guess = ProviderPresets.Guess("me@Example.org")!;
        Assert.Equal(new ServerEndpoint("imap.example.org", 993, ConnectionSecurity.SslOnConnect), guess.Imap);
        Assert.Equal(new ServerEndpoint("smtp.example.org", 465, ConnectionSecurity.SslOnConnect), guess.Smtp);
    }

    [Theory]
    [InlineData("no-at-sign")]
    [InlineData("trailing@")]
    [InlineData("me@localhost")]
    public void No_guess_without_a_real_domain(string email) => Assert.Null(ProviderPresets.Guess(email));

    [Theory]
    [InlineData("me@outlook.com", true)]
    [InlineData("me@Hotmail.com", true)]
    [InlineData("me@gmail.com", false)]
    [InlineData("me@company.example", false)]
    public void Flags_microsoft_consumer_domains(string email, bool unsupported)
    {
        Assert.Equal(unsupported, ProviderPresets.IsUnsupported(email, out var reason));
        Assert.Equal(unsupported, reason.Length > 0);
    }
}
