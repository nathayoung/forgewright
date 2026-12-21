using WinUIMail.Core.Appearance;

namespace WinUIMail.Core.Tests;

public class SettingsFinderTests
{
    private static readonly SettingText[] Settings =
    [
        new("Appearance", "App theme", "Light or dark colors for Moth", "night mode"),
        new("Reading", "Mark messages as read", "Mark read (Ctrl+Q) works too"),
        new("Calendar", "Match calendar colors to accounts"),
        new("Calendar", "New events last"),
        new("Rules", "Rules", "Sort new Inbox mail as it arrives"),
    ];

    private static IEnumerable<string> Find(string query, int limit = 10) =>
        SettingsFinder.Find(Settings, s => s, query, limit).Select(s => s.Name);

    [Theory]
    [InlineData("THEME", "App theme")]
    [InlineData("night", "App theme")]
    [InlineData("dark mode", "App theme")]
    [InlineData("  read   mark ", "Mark messages as read")]
    [InlineData("ctrl+q", "Mark messages as read")]
    public void Finds_a_setting_by_name_other_words_or_description(string query, string name) => Assert.Equal([name], Find(query));

    [Fact]
    public void Matches_in_the_name_come_first()
    {
        Assert.Equal(["Match calendar colors to accounts", "App theme"], Find("colors"));
        Assert.Equal(["New events last", "Rules"], Find("new"));
        Assert.Equal(["Match calendar colors to accounts", "New events last"], Find("cal"));
        Assert.Single(Find("cal", limit: 1));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  + ")]
    [InlineData("theme zebra")]
    [InlineData("heme")]
    public void Finds_nothing_without_a_match_for_every_word(string query) => Assert.Empty(Find(query));
}
