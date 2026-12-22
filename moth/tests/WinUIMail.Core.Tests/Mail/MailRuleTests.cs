using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;

namespace WinUIMail.Core.Tests.Mail;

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
