using WinUIMail.Core.Rendering;

namespace WinUIMail.Core.Tests;

public class SpokenTextTests
{
    [Fact]
    public void Reads_sender_subject_then_body()
    {
        Assert.Equal("From Ada.\nLunch?\n\nSee you at noon.", SpokenText.For("Ada", "Lunch?", "See you at noon."));
    }

    [Fact]
    public void Html_body_leaves_out_quoted_reply_and_pictures()
    {
        var doc = MailHtmlConverter.Convert(
            "<p>Sounds   good.</p><p><img alt='logo' src='x.png'>Thanks</p>" +
            "<blockquote><p>Earlier message</p></blockquote>");
        var spoken = SpokenText.FromDocument(doc);
        Assert.Contains("Sounds good.", spoken);
        Assert.Contains("Thanks", spoken);
        Assert.DoesNotContain("Earlier message", spoken);
        Assert.DoesNotContain("logo", spoken);
    }

    [Fact]
    public void Html_tables_are_read_cell_by_cell()
    {
        var doc = MailHtmlConverter.Convert("<table><tr><th>Item</th><th>Price</th></tr><tr><td>Tea</td><td>$3</td></tr></table>");
        var spoken = SpokenText.FromDocument(doc);
        Assert.True(spoken.IndexOf("Item") < spoken.IndexOf("Tea"));
        Assert.Contains("$3", spoken);
    }

    [Fact]
    public void Plain_text_drops_quoted_lines_and_extra_blank_lines()
    {
        var spoken = SpokenText.FromPlainText("Yes.\r\n\r\n\r\n\r\nOn Monday Ada wrote:\r\n> Can you come?\r\n>> Old");
        Assert.Equal("Yes.\n\nOn Monday Ada wrote:", spoken);
    }
}
