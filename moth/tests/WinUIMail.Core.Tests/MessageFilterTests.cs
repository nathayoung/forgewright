using WinUIMail.Core.Model;

namespace WinUIMail.Core.Tests;

public class MessageFilterTests
{
    private static MessageSummary With(MessageFlags flags) => new() { Flags = flags };

    [Fact]
    public void All_shows_everything()
    {
        Assert.True(MessageFilter.All.Matches(With(MessageFlags.None)));
        Assert.True(MessageFilter.All.Matches(With(MessageFlags.Seen)));
    }

    [Fact]
    public void Unread_hides_read_messages()
    {
        Assert.True(MessageFilter.Unread.Matches(With(MessageFlags.None)));
        Assert.False(MessageFilter.Unread.Matches(With(MessageFlags.Seen)));
    }

    [Fact]
    public void Flagged_shows_only_flagged_messages()
    {
        Assert.True(MessageFilter.Flagged.Matches(With(MessageFlags.Seen | MessageFlags.Flagged)));
        Assert.False(MessageFilter.Flagged.Matches(With(MessageFlags.Seen)));
    }
}
