using MimeKit;
using WinUIMail.Core.Rendering;

namespace WinUIMail.Core.Tests;

public class MailHtmlConverterTests
{
    private static MailDocument Convert(string html) => MailHtmlConverter.Convert(html);

    /// <summary>Plain text of a paragraph's inlines, with line breaks as "\n" and images as [alt].</summary>
    private static string Text(IEnumerable<MailInline> inlines) => string.Concat(inlines.Select(i => i switch
    {
        MailText t => t.Text,
        MailLineBreak => "\n",
        MailLink l => Text(l.Content),
        MailImage img => $"[{img.AltText}]",
        _ => "",
    }));

    private static List<MailParagraph> Paragraphs(MailDocument doc) => doc.Blocks.OfType<MailParagraph>().ToList();

    private static List<string> Lines(string html) => Paragraphs(Convert(html)).Select(p => Text(p.Inlines)).ToList();

    [Fact]
    public void Empty_or_blank_html_gives_an_empty_document()
    {
        Assert.True(Convert("").IsEmpty);
        Assert.True(Convert("<html><body>  <div>&nbsp;</div> </body></html>").IsEmpty);
    }

    [Fact]
    public void Paragraphs_and_whitespace_collapse_like_a_browser()
    {
        Assert.Equal(["Hello there, world", "Second"], Lines("<p>  Hello\n   there,  <b>world</b> </p><p>Second</p>"));
    }

    [Fact]
    public void Line_breaks_stay_inside_a_paragraph()
    {
        Assert.Equal(["One\nTwo"], Lines("<div>One<br>Two<br></div>"));
    }

    [Fact]
    public void Empty_div_lines_become_a_gap_instead_of_a_blank_paragraph()
    {
        var doc = Convert("<div>Hi Nate,</div><div><br></div><div>Thanks</div>");
        var ps = Paragraphs(doc);
        Assert.Equal(2, ps.Count);
        Assert.True(ps[0].SpaceAfter);
        Assert.False(ps[1].SpaceAfter);
    }

    [Fact]
    public void Scripts_styles_and_hidden_text_are_dropped()
    {
        var lines = Lines("""
            <html><head><title>T</title><style>p{color:red}</style></head><body>
            <div style="display:none;max-height:0">Preheader text</div>
            <span style="visibility: hidden">ghost</span>
            <script>alert(1)</script>
            <p hidden>also hidden</p>
            <p>Visible</p>
            </body></html>
            """);
        Assert.Equal(["Visible"], lines);
    }

    [Fact]
    public void Inline_styles_from_tags_and_style_attributes()
    {
        var p = Assert.Single(Paragraphs(Convert("<p><b>B</b><em>I</em><span style=\"font-weight:700;text-decoration:underline\">BU</span><code>c</code><s>x</s></p>")));
        var runs = p.Inlines.Cast<MailText>().ToList();
        Assert.Equal(MailTextStyle.Bold, runs[0].Style);
        Assert.Equal(MailTextStyle.Italic, runs[1].Style);
        Assert.Equal(MailTextStyle.Bold | MailTextStyle.Underline, runs[2].Style);
        Assert.Equal(MailTextStyle.Monospace, runs[3].Style);
        Assert.Equal(MailTextStyle.Strikethrough, runs[4].Style);
    }

    [Fact]
    public void Headings_keep_their_level()
    {
        var ps = Paragraphs(Convert("<h1>Big</h1><h3>Small</h3><p>Body</p>"));
        Assert.Equal([1, 3, 0], ps.Select(p => p.Heading));
    }

    [Fact]
    public void Links_keep_safe_targets_only()
    {
        var p = Assert.Single(Paragraphs(Convert(
            "<p>See <a href=\"https://example.com/a?b=1\">the <b>site</b></a>, <a href=\"javascript:alert(1)\">bad</a> and <a href=\"mailto:x@example.com\">mail</a>.</p>")));
        var links = p.Inlines.OfType<MailLink>().ToList();
        Assert.Equal(["https://example.com/a?b=1", "mailto:x@example.com"], links.Select(l => l.Target));
        Assert.Equal("the site", Text(links[0].Content));
        Assert.Equal("See the site, bad and mail.", Text(p.Inlines));
    }

    [Fact]
    public void A_link_around_blocks_stays_clickable_in_each_block()
    {
        var ps = Paragraphs(Convert("<a href=\"https://example.com\"><div>Top</div><div>Bottom</div></a>"));
        Assert.Equal(2, ps.Count);
        Assert.All(ps, p => Assert.Equal("https://example.com", Assert.IsType<MailLink>(Assert.Single(p.Inlines)).Target));
    }

    [Fact]
    public void Lists_get_markers_and_indents()
    {
        var ps = Paragraphs(Convert("<ul><li>One</li><li>Two<ol start=\"3\"><li>Three</li><li>Four</li></ol></li></ul><p>After</p>"));
        Assert.Equal(["•", "•", "3.", "4.", null], ps.Select(p => p.Marker));
        Assert.Equal([1, 1, 2, 2, 0], ps.Select(p => p.Indent));
        Assert.Equal(["One", "Two", "Three", "Four", "After"], ps.Select(p => Text(p.Inlines)));
    }

    [Fact]
    public void Quotes_count_their_depth()
    {
        var ps = Paragraphs(Convert("<p>Reply</p><blockquote><p>Earlier</p><blockquote>Oldest</blockquote></blockquote>"));
        Assert.Equal([0, 1, 2], ps.Select(p => p.QuoteDepth));
    }

    [Fact]
    public void Pre_keeps_lines_and_spaces()
    {
        var p = Assert.Single(Paragraphs(Convert("<pre>a  b\n  c</pre>")));
        Assert.True(p.Preformatted);
        Assert.Equal("a  b\n  c", Text(p.Inlines));
    }

    [Fact]
    public void Centered_content_is_centered()
    {
        var ps = Paragraphs(Convert("<center>A</center><div align=\"right\">B</div><p style=\"text-align:center\">C</p><p>D</p>"));
        Assert.Equal([MailAlignment.Center, MailAlignment.Right, MailAlignment.Center, MailAlignment.Left], ps.Select(p => p.Alignment));
    }

    [Fact]
    public void Layout_tables_are_unpacked_into_their_cells()
    {
        var doc = Convert("""
            <table width="100%"><tr><td>
              <table role="presentation"><tr><td>Logo text</td><td>View online</td></tr>
                <tr><td>Hello reader</td><td>Second column</td></tr></table>
            </td></tr></table>
            """);
        Assert.DoesNotContain(doc.Blocks, b => b is MailTable);
        Assert.Equal(["Logo text", "View online", "Hello reader", "Second column"], Paragraphs(doc).Select(p => Text(p.Inlines)));
    }

    [Fact]
    public void Data_tables_become_grids()
    {
        var doc = Convert("""
            <table border="1">
              <thead><tr><th>Item</th><th>Price</th></tr></thead>
              <tbody><tr><td>Tea</td><td>$3</td></tr><tr><td colspan="2">Total $3</td></tr></tbody>
            </table>
            """);
        var table = Assert.IsType<MailTable>(Assert.Single(doc.Blocks));
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal(2, table.ColumnCount);
        Assert.True(table.Rows[0].Cells[0].IsHeader);
        Assert.Equal(2, table.Rows[2].Cells[0].ColumnSpan);
        var cell = Assert.IsType<MailParagraph>(Assert.Single(table.Rows[1].Cells[1].Blocks));
        Assert.Equal("$3", Text(cell.Inlines));
    }

    [Fact]
    public void Embedded_images_carry_their_bytes_and_remote_ones_never_do()
    {
        var png = System.Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47]);
        var p = Assert.Single(Paragraphs(Convert(
            $"<p><img src=\"data:image/png;base64,{png}\" width=\"40\" alt=\"logo\">" +
            "<img src=\"https://tracker.example/pixel.gif\" width=\"1\" height=\"1\">" +
            "<img src=\"https://cdn.example/hero.jpg\" alt=\"Sale banner\" style=\"width:600px\">" +
            "<img src=\"https://cdn.example/spacer.gif\"></p>")));
        var images = p.Inlines.OfType<MailImage>().ToList();
        Assert.Equal(2, images.Count);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], images[0].Data);
        Assert.Equal(40, images[0].Width);
        Assert.True(images[1].IsRemote);
        Assert.Equal("https://cdn.example/hero.jpg", images[1].RemoteUrl);
        Assert.Equal(600, images[1].Width);
    }

    [Fact]
    public void Svg_data_images_are_not_decoded()
    {
        Assert.Null(MailHtmlConverter.DecodeDataUri("data:image/svg+xml;base64,PHN2Zz4="));
        Assert.Null(MailHtmlConverter.DecodeDataUri("data:image/png,notbase64"));
    }

    [Fact]
    public void Very_long_messages_are_cut_off_and_say_so()
    {
        var html = string.Concat(Enumerable.Range(0, MailHtmlConverter.MaxBlocks + 50).Select(i => $"<p>{i}</p>"));
        var doc = Convert(html);
        Assert.True(doc.WasTruncated);
        Assert.Equal(MailHtmlConverter.MaxBlocks, doc.Blocks.Count);
    }

    [Fact]
    public void Broken_html_still_converts()
    {
        Assert.Equal(["Hello world", "next"], Lines("<p>Hello <b>world<p>next"));
    }
}

public class InlineImagesTests
{
    [Fact]
    public void Cid_pictures_are_copied_into_the_html()
    {
        var builder = new BodyBuilder();
        var image = builder.LinkedResources.Add("logo.png", new byte[] { 1, 2, 3 }, new ContentType("image", "png"));
        image.ContentId = "logo123@example";
        builder.HtmlBody = "<p><img src=\"cid:logo123@example\"> <img src=\"cid:missing\"></p>";
        var message = new MimeMessage { Body = builder.ToMessageBody() };

        var html = InlineImages.Embed(message.HtmlBody, message.BodyParts)!;

        Assert.Contains("src=\"data:image/png;base64,AQID\"", html);
        Assert.Contains("src=\"cid:missing\"", html);
    }

    [Fact]
    public void Html_without_cid_links_is_untouched()
    {
        const string html = "<p>Hi</p>";
        Assert.Same(html, InlineImages.Embed(html, []));
    }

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
}
