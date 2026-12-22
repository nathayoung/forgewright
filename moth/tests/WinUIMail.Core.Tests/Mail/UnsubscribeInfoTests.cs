using WinUIMail.Core.Mail;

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
