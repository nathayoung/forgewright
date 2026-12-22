using WinUIMail.Core.Accounts;
using WinUIMail.Core.Model;
using WinUIMail.Core.Sending;

namespace WinUIMail.Core.Tests;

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
