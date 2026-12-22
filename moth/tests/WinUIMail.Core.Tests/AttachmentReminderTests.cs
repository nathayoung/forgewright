using WinUIMail.Core.Sending;

namespace WinUIMail.Core.Tests;

public class AttachmentReminderTests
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
}
