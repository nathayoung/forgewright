using WinUIMail.Core.Accounts;

namespace WinUIMail.Core.Tests;

public class ProviderPresetsTests
{
    [Theory]
    [InlineData("me@gmail.com", "imap.gmail.com")]
    [InlineData("me@GoogleMail.com", "imap.gmail.com")]
    [InlineData("me@icloud.com", "imap.mail.me.com")]
    [InlineData("me@fastmail.com", "imap.fastmail.com")]
    public void Known_domains_resolve(string email, string imapHost)
    {
        Assert.True(ProviderPresets.TryGet(email, out var preset));
        Assert.Equal(imapHost, preset.Imap.Host);
        var account = ProviderPresets.CreateAccount("Me", email)!;
        Assert.Equal(email, account.UserName);
        account.Validate();
    }

    [Theory]
    [InlineData("me@unknown.example")]
    [InlineData("no-at-sign")]
    [InlineData("trailing@")]
    public void Unknown_or_malformed_addresses_do_not_resolve(string email)
    {
        Assert.False(ProviderPresets.TryGet(email, out _));
        Assert.Null(ProviderPresets.CreateAccount("Me", email));
    }
}
