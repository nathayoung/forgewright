using WinUIMail.Core.Sync;

namespace WinUIMail.Core.Tests;

public class PreviewsTests
{
    [Fact]
    public void Html_codes_and_invisible_padding_are_cleaned_up()
    {
        Assert.Equal("Order date 12-16-2026", Previews.Make("Order date 12-&#8203;16-2026", null));
        Assert.Equal("Sale today ends soon", Previews.Clean("Sale today\u200C\u00A0\u034F &zwnj; &nbsp; ends\u200B soon"));
        Assert.Equal("AT&T bill", Previews.Clean("AT&T bill"));
        Assert.Equal("", Previews.Clean(null));
        Assert.Null(Previews.Make("&#8203;&zwnj;", null));
    }

    [Fact]
    public void Prefers_text_and_drops_quoted_lines() =>
        Assert.Equal("Thanks! Sounds good.", Previews.Make("Thanks!\n> earlier\n>> older\nSounds good.", "<b>ignored</b>"));

    [Fact]
    public void Falls_back_to_html_without_tags_styles_or_entities() =>
        Assert.Equal("Hello & welcome",
            Previews.Make(null, "<html><head><style>p{}</style></head><body><p>Hello &amp;</p> <div>welcome</div></body></html>"));

    [Fact]
    public void Truncates_with_ellipsis() =>
        Assert.Equal("abcde…", Previews.Make(new string('a', 1) + "bcdefghij", null, 5));

    [Fact]
    public void Returns_null_when_there_is_no_text() =>
        Assert.Null(Previews.Make("  ", null));
}
