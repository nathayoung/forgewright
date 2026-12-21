using MailKit;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Model;
using WinUIMail.Core.Sending;
using WinUIMail.Core.Sync;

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

public class FolderRolesTests
{
    [Theory]
    [InlineData(FolderAttributes.Sent, "[Gmail]/Sent Mail", "Sent Mail", FolderRole.Sent)]
    [InlineData(FolderAttributes.Trash, "Bin", "Bin", FolderRole.Trash)]
    [InlineData(FolderAttributes.None, "INBOX", "INBOX", FolderRole.Inbox)]
    [InlineData(FolderAttributes.None, "Deleted Items", "Deleted Items", FolderRole.Trash)]
    [InlineData(FolderAttributes.None, "INBOX.Spam", "Spam", FolderRole.Junk)]
    [InlineData(FolderAttributes.None, "Receipts", "Receipts", FolderRole.Other)]
    [InlineData(FolderAttributes.All, "[Gmail]/All Mail", "All Mail", FolderRole.All)]
    public void Detects_roles(FolderAttributes attrs, string fullName, string name, FolderRole expected) =>
        Assert.Equal(expected, FolderRoles.Detect(attrs, fullName, name));
}

public class PreviewsTests
{
    [Fact]
    public void Html_codes_and_invisible_padding_are_cleaned_up()
    {
        Assert.Equal("Order date 12-16-2026", Previews.Make("Order date 12-&#8203;16-2026", null));
        Assert.Equal("Sale today ends soon", Previews.Clean("Sale today\u200C\u00A0\u034F &zwnj; &nbsp; ends\u200B soon"));
        Assert.Equal("AT&T bill", Previews.Clean("AT&T bill"));
        Assert.Equal("", Previews.Clean(null));
        Assert.Null(Previews.Make("&#8203;&zwnj;", null));
    }

    [Fact]
    public void Prefers_text_and_drops_quoted_lines() =>
        Assert.Equal("Thanks! Sounds good.", Previews.Make("Thanks!\n> earlier\n>> older\nSounds good.", "<b>ignored</b>"));

    [Fact]
    public void Falls_back_to_html_without_tags_styles_or_entities() =>
        Assert.Equal("Hello & welcome",
            Previews.Make(null, "<html><head><style>p{}</style></head><body><p>Hello &amp;</p> <div>welcome</div></body></html>"));

    [Fact]
    public void Truncates_with_ellipsis() =>
        Assert.Equal("abcde…", Previews.Make(new string('a', 1) + "bcdefghij", null, 5));

    [Fact]
    public void Returns_null_when_there_is_no_text() =>
        Assert.Null(Previews.Make("  ", null));
}

public class OutgoingMessageTests
{
    private static readonly MailAccount Account = TestAccounts.Create(email: "me@example.com");

    [Fact]
    public void Builds_mime_with_recipients_threading_and_attachments()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero));
        var msg = new OutgoingMessage
        {
            To = [new EmailAddress("Bob", "bob@example.com")],
            Cc = [new EmailAddress(null, "carol@example.com")],
            Bcc = [new EmailAddress(null, "dave@example.com")],
            Subject = "Re: Plans",
            TextBody = "Sounds good",
            HtmlBody = "<p>Sounds good</p>",
            InReplyTo = "abc@example.com",
            References = ["root@example.com", "abc@example.com"],
            Attachments = [new OutgoingAttachment("notes.txt", "text/plain", "hi"u8.ToArray())],
        }.ToMimeMessage(Account, clock);

        Assert.Equal("\"Test User\" <me@example.com>", msg.From.ToString());
        Assert.Equal("\"Bob\" <bob@example.com>", msg.To.ToString());
        Assert.Equal("carol@example.com", msg.Cc.ToString());
        Assert.Equal("dave@example.com", msg.Bcc.ToString());
        Assert.Equal("Re: Plans", msg.Subject);
        Assert.Equal("abc@example.com", msg.InReplyTo);
        Assert.Equal(["root@example.com", "abc@example.com"], msg.References);
        Assert.EndsWith("@example.com", msg.MessageId);
        Assert.Equal(clock.GetUtcNow(), msg.Date.ToUniversalTime());
        Assert.Equal("Sounds good", msg.TextBody);
        Assert.Equal("<p>Sounds good</p>", msg.HtmlBody);
        Assert.Equal("notes.txt", Assert.Single(msg.Attachments).ContentDisposition!.FileName);
    }

    [Fact]
    public void Requires_a_recipient() =>
        Assert.Throws<InvalidOperationException>(() => new OutgoingMessage { Subject = "x" }.ToMimeMessage(Account));
}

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

public class HtmlBodyFrameTests
{
    [Fact]
    public void Scaled_pages_keep_the_policy_and_add_a_zoom()
    {
        var normal = WinUIMail.Core.Rendering.HtmlBodyFrame.Wrap("<p>Hi</p>", 1.0);
        Assert.Equal(WinUIMail.Core.Rendering.HtmlBodyFrame.Wrap("<p>Hi</p>"), normal);

        var large = WinUIMail.Core.Rendering.HtmlBodyFrame.Wrap("<p>Hi</p>", 1.25);
        Assert.Contains("default-src 'none'", large);
        Assert.Contains("html{zoom:1.25}", large);
        Assert.EndsWith("<p>Hi</p>", large);
    }

    [Fact]
    public void Puts_the_policy_first_and_keeps_the_message()
    {
        var html = WinUIMail.Core.Rendering.HtmlBodyFrame.Wrap("<!doctype html><html><body><p>Hi</p></body></html>");
        Assert.StartsWith("<!DOCTYPE html><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\"", html);
        Assert.Contains("default-src 'none'", html);
        Assert.EndsWith("<html><body><p>Hi</p></body></html>", html);
        Assert.Equal(1, html.Split("<!DOCTYPE", StringSplitOptions.None).Length - 1);
    }
}
