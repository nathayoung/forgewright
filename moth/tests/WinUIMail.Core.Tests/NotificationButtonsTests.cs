using WinUIMail.Core.Appearance;

namespace WinUIMail.Core.Tests;

public class NotificationButtonsTests
{
    private static IReadOnlyList<string> Load(string? saved) =>
        NotificationButtons.Load(saved, NotificationButtons.Mail, NotificationButtons.MailDefault);

    [Fact]
    public void Never_changed_gives_the_usual_buttons_and_empty_gives_none()
    {
        Assert.Equal(["read", "archive"], Load(null));
        Assert.Empty(Load(""));
        Assert.Equal(["reply", "junk"], Load(NotificationButtons.Save(["reply", "junk"])));
    }

    [Fact]
    public void Unknown_repeated_and_extra_buttons_are_skipped() =>
        Assert.Equal(["flag", "pin", "delete"], Load("flag,nonsense,flag,join,pin,delete,junk"));

    [Fact]
    public void Choosing_a_button_that_is_already_there_trades_places()
    {
        Assert.Equal(["archive", "read"], NotificationButtons.Choose(["read", "archive"], 0, "archive"));
        Assert.Equal(["read", "flag"], NotificationButtons.Choose(["read", "archive"], 1, "flag"));
        Assert.Equal(["read", "archive", "pin"], NotificationButtons.Choose(["read", "archive"], 2, "pin"));
        Assert.Equal(["archive"], NotificationButtons.Choose(["read", "archive"], 0, null));
    }
}
