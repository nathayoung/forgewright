using WinUIMail.Core.Model;
using WinUIMail.Core.Sending;

namespace WinUIMail.Core.Tests;

public class AddressListTests
{
    [Fact]
    public void Parses_names_commas_and_semicolons_and_skips_repeats()
    {
        var (addresses, invalid) = AddressList.Parse("Ada Lovelace <ada@example.com>; bob@example.com, \"Smith, Jo\" <jo@example.org>; ADA@example.com");
        Assert.Empty(invalid);
        Assert.Equal(["ada@example.com", "bob@example.com", "jo@example.org"], addresses.Select(a => a.Address));
        Assert.Equal("Smith, Jo", addresses[2].Name);
    }

    [Theory]
    [InlineData("bob")]
    [InlineData("bob@localhost")]
    [InlineData("bob@example.")]
    public void Flags_unusable_addresses(string text) => Assert.Equal([text], AddressList.Parse(text).Invalid);

    [Fact]
    public void Formats_back_into_the_box()
    {
        var text = AddressList.Format([new("Smith, Jo", "jo@example.org"), new(null, "bob@example.com")]);
        Assert.Equal("\"Smith, Jo\" <jo@example.org>; bob@example.com", text);
        Assert.Equal(2, AddressList.Parse(text).Addresses.Count);
    }
}

public class ComposedTextTests
{
    [Fact]
    public void Html_keeps_formatting_lists_and_links_and_escapes_text()
    {
        var text = new ComposedText([
            new([new("Hi "), new("there", Bold: true), new(" <you>")]),
            new([new("one")], ComposedListKind.Bulleted),
            new([new("two")], ComposedListKind.Bulleted),
            new([new("Moth", Link: "https://example.com/?a=1&b=2")]),
            new([new("bad", Link: "javascript:alert(1)")]),
            new([new("")]),
        ]);
        var html = text.ToHtml();
        Assert.Contains("<div>Hi <b>there</b> &lt;you&gt;</div>", html);
        Assert.Contains("<ul><li>one</li>\n<li>two</li>\n</ul>", html);
        Assert.Contains("<a href=\"https://example.com/?a=1&amp;b=2\">Moth</a>", html);
        Assert.DoesNotContain("javascript", html);
        Assert.False(html.TrimEnd().EndsWith("<div><br></div>"), "trailing blank lines are dropped");
    }

    [Fact]
    public void Plain_text_numbers_lists_and_shows_link_targets()
    {
        var text = new ComposedText([
            new([new("a")], ComposedListKind.Numbered),
            new([new("b")], ComposedListKind.Numbered),
            new([new("site", Link: "https://example.com")]),
        ]);
        Assert.Equal("1. a\r\n2. b\r\nsite <https://example.com>\r\n", text.ToPlainText());
    }
}

public class ComposeStartTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private const string Me = "me@example.com";

    private static MessageSummary Original(EmailAddress from, EmailAddress[] to, EmailAddress[]? cc = null, string subject = "Plans") => new()
    {
        Id = 7,
        MessageId = "abc@example.com",
        Subject = subject,
        From = from,
        To = to,
        Cc = cc ?? [],
        Date = new DateTimeOffset(2026, 12, 21, 9, 5, 0, TimeSpan.Zero),
    };

    private static readonly EmailAddress Ada = new("Ada", "ada@example.com");
    private static readonly EmailAddress Bob = new("Bob", "bob@example.com");
    private static readonly EmailAddress Cy = new(null, "cy@example.com");
    private static readonly EmailAddress MeAddress = new("Me", "ME@example.com");

    [Fact]
    public void Reply_goes_to_the_sender_with_Re_and_threading()
    {
        var start = ComposeStart.For(ComposeKind.Reply, Account, Me, Original(Ada, [MeAddress, Bob]), null);
        Assert.Equal([Ada], start.To);
        Assert.Empty(start.Cc);
        Assert.Equal("Re: Plans", start.Subject);
        Assert.Equal("abc@example.com", start.InReplyTo);
        Assert.Equal(["abc@example.com"], start.References);
        Assert.StartsWith("On ", start.Original!.Header);
        Assert.EndsWith("Ada <ada@example.com> wrote:", start.Original.Header);
    }

    [Fact]
    public void Reply_all_leaves_me_out_and_keeps_cc()
    {
        var start = ComposeStart.For(ComposeKind.ReplyAll, Account, Me, Original(Ada, [MeAddress, Bob], [Cy, Bob]), null);
        Assert.Equal([Ada, Bob], start.To);
        Assert.Equal([Cy], start.Cc);
    }

    [Fact]
    public void Replying_to_my_own_sent_mail_goes_to_its_recipients()
    {
        var start = ComposeStart.For(ComposeKind.Reply, Account, Me, Original(MeAddress, [Bob]), null);
        Assert.Equal([Bob], start.To);
    }

    [Theory]
    [InlineData("RE: Plans", ComposeKind.Reply, "RE: Plans")]
    [InlineData("Plans", ComposeKind.Forward, "Fw: Plans")]
    [InlineData("Fwd: Plans", ComposeKind.Forward, "Fwd: Plans")]
    public void Subject_prefix_is_not_doubled(string subject, ComposeKind kind, string expected) =>
        Assert.Equal(expected, ComposeStart.For(kind, Account, Me, Original(Ada, [MeAddress], subject: subject), null).Subject);

    [Fact]
    public void Forward_has_no_recipients_and_a_forward_header()
    {
        var start = ComposeStart.For(ComposeKind.Forward, Account, Me, Original(Ada, [MeAddress]), null);
        Assert.Empty(start.To);
        Assert.Null(start.InReplyTo);
        Assert.Contains("Forwarded message", start.Original!.Header);
        Assert.Contains("Subject: Plans", start.Original.Header);
    }
}

public class MailComposerTests
{
    [Fact]
    public void Reply_quotes_the_original_under_the_typed_text()
    {
        var start = ComposeStart.For(ComposeKind.Reply, Guid.NewGuid(), "me@example.com", new MessageSummary
        {
            Subject = "Plans",
            MessageId = "abc@example.com",
            From = new("Ada", "ada@example.com"),
            Date = DateTimeOffset.UnixEpoch,
        }, new MessageBody
        {
            TextBody = "Lunch?\n> earlier",
            HtmlBody = "<html><head><style>body{color:red}</style></head><body><p>Lunch?</p><script>x()</script></body></html>",
        });

        var message = MailComposer.Build(start, ComposedText.FromPlainText("Yes!"), start.To, [], [], start.Subject, []);

        Assert.Contains("<div>Yes!</div>", message.HtmlBody);
        Assert.Contains("data-moth=\"text\"", message.HtmlBody);
        Assert.Contains("<blockquote", message.HtmlBody);
        Assert.Contains("<p>Lunch?</p>", message.HtmlBody);
        Assert.DoesNotContain("color:red", message.HtmlBody);
        Assert.DoesNotContain("<script", message.HtmlBody);
        Assert.StartsWith("Yes!\r\n\r\nOn ", message.TextBody);
        Assert.Contains("> Lunch?\r\n>> earlier", message.TextBody);
        Assert.Equal("abc@example.com", message.InReplyTo);
    }

    [Fact]
    public void Forward_of_html_only_mail_gets_readable_text()
    {
        var start = ComposeStart.For(ComposeKind.Forward, Guid.NewGuid(), "me@example.com",
            new MessageSummary { Subject = "News", From = new(null, "news@example.com") },
            new MessageBody { HtmlBody = "<p>Line one</p><p>Line <b>two</b></p>" });

        var message = MailComposer.Build(start, ComposedText.Empty, [new(null, "bob@example.com")], [], [], start.Subject, []);

        Assert.Contains("Line one\nLine two".Replace("\n", "\r\n"), message.TextBody);
        Assert.DoesNotContain("> Line", message.TextBody);
    }
}
