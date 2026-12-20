using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;

namespace WinUIMail.Core.Tests.Mail;

public class ConversationTests
{
    private static long _id;

    private static MessageSummary M(string subject, string? id = null, string? inReplyTo = null, string[]? refs = null,
        int day = 1, bool read = true) => new()
    {
        Id = ++_id,
        Uid = (uint)_id,
        Subject = subject,
        MessageId = id,
        InReplyTo = inReplyTo,
        References = refs ?? [],
        Date = new DateTimeOffset(2026, 12, day, 9, 0, 0, TimeSpan.Zero),
        Flags = read ? MessageFlags.Seen : MessageFlags.None,
        From = new EmailAddress("Ann", "ann@example.com"),
    };

    [Theory]
    [InlineData("Re: Lunch", "Lunch")]
    [InlineData("RE: Fwd: Lunch", "Lunch")]
    [InlineData("Re[2]: Lunch", "Lunch")]
    [InlineData("AW: WG: Lunch", "Lunch")]
    [InlineData("[team] Re: Lunch  plans", "Lunch plans")]
    [InlineData("Lunch: today?", "Lunch: today?")]
    [InlineData("", "")]
    public void Normalize_takes_off_reply_and_forward_prefixes(string subject, string expected) =>
        Assert.Equal(expected, Subjects.Normalize(subject));

    [Fact]
    public void Replies_join_by_headers_and_newest_activity_comes_first()
    {
        var first = M("Plans", "a@x", day: 1);
        var reply = M("Re: Plans", "b@x", inReplyTo: "a@x", refs: ["a@x"], day: 3, read: false);
        var other = M("Invoice", "c@x", day: 2);
        var groups = Conversations.Group([first, other, reply]);

        Assert.Equal(2, groups.Count);
        Assert.Equal(2, groups[0].Count);
        Assert.Same(reply, groups[0].Latest);
        Assert.Equal(1, groups[0].UnreadCount);
        Assert.Same(other, groups[1].Latest);
    }

    [Fact]
    public void A_reply_without_headers_joins_by_subject_but_equal_subjects_alone_do_not()
    {
        var a = M("Weekly update", "a@x", day: 1);
        var b = M("Weekly update", "b@x", day: 8);
        var reply = M("RE: Weekly update", "c@x", day: 9);
        var groups = Conversations.Group([a, b, reply]);
        // The reply joins the latest earlier message with its subject; the older one stays on its own.
        Assert.Equal(2, groups.Count);
        Assert.Equal([reply, b], groups[0].Messages);

        Assert.Equal(2, Conversations.Group([M("Weekly update", "d@x"), M("Weekly update", "e@x")]).Count);
    }

    [Fact]
    public void Shared_reference_joins_messages_even_when_the_first_is_missing()
    {
        var r1 = M("Re: Trip", "r1@x", inReplyTo: "root@x", refs: ["root@x"]);
        var r2 = M("Re: Trip", "r2@x", refs: ["root@x", "r1@x"]);
        Assert.Single(Conversations.Group([r1, r2]));
    }

    [Fact]
    public void Message_ids_parse_from_headers()
    {
        Assert.Equal(["a@x", "b@y"], MessageIds.Parse("<a@x> <b@y>"));
        Assert.Equal("a@x", MessageIds.Clean(" <a@x>"));
        Assert.Equal(["bare@x"], MessageIds.Parse("bare@x"));
        Assert.Empty(MessageIds.Parse(null));
        Assert.Equal(["a@x", "b@y"], MessageIds.Parse(MessageIds.Join(["a@x", "b@y"])));
    }
}
