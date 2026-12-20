using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;

namespace WinUIMail.Core.Tests.Mail;

public class UnsubscribeInfoTests
{
    [Fact]
    public void One_click_needs_https_and_the_post_header()
    {
        var info = UnsubscribeInfo.Parse("<mailto:leave@list.example?subject=bye>, <https://list.example/u/123>",
            "List-Unsubscribe=One-Click");
        Assert.NotNull(info);
        Assert.True(info.OneClick);
        Assert.Equal(UnsubscribeMethod.OneClick, info.Method);
        Assert.Equal("https://list.example/u/123", info.WebLink!.AbsoluteUri);
        Assert.Equal("leave@list.example", info.MailTo);
        Assert.Equal("bye", info.MailSubject);

        var roundTrip = UnsubscribeInfo.Decode(info.Encode());
        Assert.Equal(info, roundTrip);
    }

    [Fact]
    public void Without_the_post_header_email_wins_over_a_web_page()
    {
        var info = UnsubscribeInfo.Parse("<https://list.example/u>, <mailto:leave@list.example>", null)!;
        Assert.Equal(UnsubscribeMethod.Email, info.Method);
        Assert.Equal(UnsubscribeMethod.WebPage, UnsubscribeInfo.Parse("<https://list.example/u>", null)!.Method);
    }

    [Fact]
    public void Plain_http_and_junk_are_ignored()
    {
        Assert.Null(UnsubscribeInfo.Parse("<http://list.example/u>", "List-Unsubscribe=One-Click"));
        Assert.Null(UnsubscribeInfo.Parse("nonsense", null));
        Assert.Null(UnsubscribeInfo.Parse(null, null));
    }
}

public class MailRuleTests
{
    private static readonly Guid Account = Guid.NewGuid();

    private static MessageSummary Msg(string from = "deals@shop.example", string subject = "Big sale", string to = "me@example.com") => new()
    {
        Subject = subject,
        From = new EmailAddress(from.Split('@')[0], from),
        To = [new EmailAddress(null, to)],
    };

    [Fact]
    public void Every_filled_condition_must_match_ignoring_case()
    {
        var rule = new MailRule { FromContains = "SHOP.example", SubjectContains = "sale", MarkRead = true };
        Assert.True(rule.Matches(Msg(), Account));
        Assert.False(rule.Matches(Msg(subject: "Your receipt"), Account));
        Assert.False(new MailRule { MarkRead = true }.Matches(Msg(), Account)); // no conditions: never
        Assert.False(rule with { Enabled = false } is var off && off.Matches(Msg(), Account));
        Assert.False((rule with { AccountId = Guid.NewGuid() }).Matches(Msg(), Account));
        Assert.True(new MailRule { ToContains = "me@" }.Matches(Msg(), Account));
    }

    [Fact]
    public void Plan_combines_rules_in_order_until_stop()
    {
        var rules = new[]
        {
            new MailRule { Id = 1, Order = 0, FromContains = "shop", MoveToFolder = "Shopping" },
            new MailRule { Id = 2, Order = 1, SubjectContains = "sale", MarkRead = true, MoveToFolder = "Other", StopAfter = true },
            new MailRule { Id = 3, Order = 2, FromContains = "shop", Flag = true },
        };
        var plan = RuleEngine.Plan(rules, Msg(), Account)!;
        Assert.Equal("Shopping", plan.MoveToFolder);
        Assert.True(plan.MarkRead);
        Assert.False(plan.Flag);
        Assert.Equal([1L, 2L], plan.RuleIds);
        Assert.Null(RuleEngine.Plan(rules, Msg(from: "friend@example.com", subject: "Hi"), Account));
    }

    [Fact]
    public void Describe_reads_like_a_sentence() =>
        Assert.Equal("From contains \u201Cshop\u201D \u2192 move to Shopping, mark read",
            new MailRule { FromContains = "shop", MoveToFolder = "Shopping", MarkRead = true }.Describe());
}

public class SnoozeTimesTests
{
    [Fact]
    public void Later_today_rounds_up_and_rolls_to_tomorrow_late_in_the_day()
    {
        Assert.Equal(new DateTime(2026, 12, 21, 14, 0, 0), SnoozeTimes.LaterToday(new DateTime(2026, 12, 21, 10, 30, 0)));
        Assert.Equal(new DateTime(2026, 12, 22, 8, 0, 0), SnoozeTimes.LaterToday(new DateTime(2026, 12, 21, 19, 0, 0)));
    }

    [Fact]
    public void Weekend_and_next_week()
    {
        var monday = new DateTime(2026, 12, 21, 10, 0, 0); // a Monday
        Assert.Equal(new DateTime(2026, 12, 26, 9, 0, 0), SnoozeTimes.ThisWeekend(monday));
        Assert.Equal(new DateTime(2026, 12, 28, 8, 0, 0), SnoozeTimes.NextWeek(monday));
        var saturday = new DateTime(2026, 12, 26, 10, 0, 0);
        Assert.Equal(new DateTime(2027, 1, 2, 9, 0, 0), SnoozeTimes.ThisWeekend(saturday));
        Assert.Equal(new DateTime(2026, 12, 22, 8, 0, 0), SnoozeTimes.Tomorrow(monday));
    }
}

public class ContactSuggestionsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void People_you_wrote_to_rank_first_and_automated_senders_are_left_out()
    {
        var s = new ContactSuggestions(
        [
            new ContactSighting(new EmailAddress("Anna Berg", "anna@example.com"), Now.AddDays(-1), Sent: false),
            new ContactSighting(new EmailAddress("Anna Berg", "anna@example.com"), Now.AddDays(-2), Sent: false),
            new ContactSighting(new EmailAddress(null, "andy@work.example"), Now.AddDays(-3), Sent: true),
            new ContactSighting(new EmailAddress("Amazon", "no-reply@amazon.example"), Now, Sent: false),
            new ContactSighting(new EmailAddress("Me", "me@example.com"), Now, Sent: true),
        ], Now, ["me@example.com"]);

        var found = s.Suggest("an");
        Assert.Equal(["andy@work.example", "anna@example.com"], found.Select(a => a.Address));
        Assert.Equal("anna@example.com", Assert.Single(s.Suggest("berg")).Address);
        Assert.Empty(s.Suggest("me"));
        Assert.Empty(s.Suggest("amaz"));
        Assert.Equal(["anna@example.com"], s.Suggest("an", exclude: ["andy@work.example"]).Select(a => a.Address));
    }
}
