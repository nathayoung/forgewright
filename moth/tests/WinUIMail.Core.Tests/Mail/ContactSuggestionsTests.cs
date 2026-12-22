using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;

namespace WinUIMail.Core.Tests.Mail;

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
