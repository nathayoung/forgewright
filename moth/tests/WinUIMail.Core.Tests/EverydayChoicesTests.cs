using WinUIMail.Core.Appearance;
using WinUIMail.Core.Rendering;
using WinUIMail.Core.Sending;

namespace WinUIMail.Core.Tests;

public class EverydayChoicesTests
{
    [Theory]
    [InlineData("See attached.")]
    [InlineData("I've ATTACHED the plan")]
    [InlineData("The attachment has the numbers")]
    [InlineData("I'm attaching two photos")]
    [InlineData("Please find enclosed the form")]
    [InlineData("It's attached to this email")]
    [InlineData("Attached to the email is the form")]
    public void Mail_that_promises_a_file_is_spotted(string text)
    {
        Assert.NotNull(AttachmentReminder.FindMention("Hello", text));
        Assert.NotNull(AttachmentReminder.FindMention(text, null));
    }

    [Theory]
    [InlineData("Lunch on Friday?")]
    [InlineData("There is no attachment, just this")]
    [InlineData("Thanks for your attachment")]
    [InlineData("The shelf is attached to the wall")]
    [InlineData("> See attached\r\nThanks!")]
    [InlineData("I'm unattached")]
    [InlineData("")]
    public void Other_mail_is_not(string text) => Assert.Null(AttachmentReminder.FindMention("Hi", text));

    [Theory]
    [InlineData("2026-12-21 23:00", true)]
    [InlineData("2026-12-22 06:59", true)]
    [InlineData("2026-12-22 07:00", false)]
    [InlineData("2026-12-21 21:59", false)]
    [InlineData("2026-12-26 12:00", false)] // a Saturday
    public void Quiet_hours_can_cross_midnight(string at, bool quiet) =>
        Assert.Equal(quiet, new QuietHours(22 * 60, 7 * 60, false).IsQuiet(At(at)));

    [Fact]
    public void Quiet_hours_within_a_day_none_at_all_and_weekends()
    {
        var lunch = new QuietHours(12 * 60, 13 * 60, false);
        Assert.True(lunch.IsQuiet(At("2026-12-21 12:30")));
        Assert.False(lunch.IsQuiet(At("2026-12-21 13:00")));
        var none = new QuietHours(480, 480, false);
        Assert.False(none.IsQuiet(At("2026-12-21 08:00")));
        var weekends = none with { Weekends = true };
        Assert.True(weekends.IsQuiet(At("2026-12-26 12:00")));
        Assert.True(weekends.IsQuiet(At("2026-12-27 12:00")));
        Assert.False(weekends.IsQuiet(At("2026-12-28 12:00")));
        Assert.False(none.IsQuiet(At("2026-12-27 12:00")));
    }

    [Theory]
    [InlineData(AfterRemoving.Next, 2, 5, 2)]
    [InlineData(AfterRemoving.Next, 5, 5, 4)]
    [InlineData(AfterRemoving.Previous, 2, 5, 1)]
    [InlineData(AfterRemoving.Previous, 0, 5, 0)]
    [InlineData(AfterRemoving.Nothing, 2, 5, -1)]
    [InlineData(AfterRemoving.Next, 0, 0, -1)]
    [InlineData(AfterRemoving.Previous, 0, 0, -1)]
    public void What_opens_after_a_message_is_removed(AfterRemoving choice, int removed, int left, int opens) =>
        Assert.Equal(opens, choice.IndexToOpen(removed, left));

    [Theory]
    [InlineData(1)]
    [InlineData(127)]
    [InlineData(128)]
    [InlineData(300)]
    [InlineData(1500)]
    public void Mail_in_deeply_nested_tables_still_shows(int levels)
    {
        var html = string.Concat(Enumerable.Repeat("<table><tr><td>", levels)) + "The middle" +
                   string.Concat(Enumerable.Repeat("</td></tr></table>", levels)) + "<p>The end</p>";
        var text = SpokenText.FromDocument(MailHtmlConverter.Convert(html));
        Assert.Contains("The middle", text);
        Assert.Contains("The end", text);
    }

    private static DateTime At(string text) => DateTime.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
}
