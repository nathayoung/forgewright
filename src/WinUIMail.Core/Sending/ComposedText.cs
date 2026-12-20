using System.Net;
using System.Text;

namespace WinUIMail.Core.Sending;

/// <summary>A run of text with one look, as typed in the new mail window.</summary>
public sealed record ComposedRun(string Text, bool Bold = false, bool Italic = false, bool Underline = false,
    bool Strikethrough = false, string? Link = null);

public enum ComposedListKind { None, Bulleted, Numbered }

/// <summary>One paragraph of the editor: its runs, and whether it is a list item.</summary>
public sealed record ComposedParagraph(IReadOnlyList<ComposedRun> Runs, ComposedListKind List = ComposedListKind.None)
{
    public string PlainText => string.Concat(Runs.Select(r => r.Text));
}

/// <summary>
/// What was typed in the new mail window, independent of the WinUI editor (the app reads its RichEditBox into
/// this). Turned into the HTML and plain-text parts of the outgoing message.
/// </summary>
public sealed record ComposedText(IReadOnlyList<ComposedParagraph> Paragraphs)
{
    public static ComposedText Empty { get; } = new([]);

    /// <summary>Plain text, one paragraph per line (each line may still be long; mail apps wrap it).</summary>
    public static ComposedText FromPlainText(string text) =>
        new(text.ReplaceLineEndings("\n").Split('\n').Select(l => new ComposedParagraph([new ComposedRun(l)])).ToList());

    /// <summary>
    /// Text and simple formatting of a converted HTML body (a reopened draft), back into editor paragraphs. Pictures and
    /// tables are flattened to their text, since the editor doesn't hold them.
    /// </summary>
    public static ComposedText FromDocument(Rendering.MailDocument document)
    {
        var paragraphs = new List<ComposedParagraph>();
        foreach (var block in document.Blocks) AddBlock(paragraphs, block);
        return new ComposedText(paragraphs);
    }

    private static void AddBlock(List<ComposedParagraph> paragraphs, Rendering.MailBlock block)
    {
        switch (block)
        {
            case Rendering.MailParagraph p:
                var runs = new List<ComposedRun>();
                foreach (var inline in p.Inlines) AddInline(runs, inline, null);
                var list = p.Marker switch
                {
                    null => ComposedListKind.None,
                    "•" or "◦" or "▪" => ComposedListKind.Bulleted,
                    _ => ComposedListKind.Numbered,
                };
                paragraphs.Add(new ComposedParagraph(runs, list));
                break;
            case Rendering.MailTable t:
                foreach (var cell in t.Rows.SelectMany(r => r.Cells))
                foreach (var inner in cell.Blocks)
                    AddBlock(paragraphs, inner);
                break;
        }
    }

    private static void AddInline(List<ComposedRun> runs, Rendering.MailInline inline, string? link)
    {
        switch (inline)
        {
            case Rendering.MailText t:
                runs.Add(new ComposedRun(t.Text,
                    Bold: t.Style.HasFlag(Rendering.MailTextStyle.Bold),
                    Italic: t.Style.HasFlag(Rendering.MailTextStyle.Italic),
                    Underline: t.Style.HasFlag(Rendering.MailTextStyle.Underline),
                    Strikethrough: t.Style.HasFlag(Rendering.MailTextStyle.Strikethrough),
                    Link: link));
                break;
            case Rendering.MailLineBreak:
                runs.Add(new ComposedRun("\n", Link: link));
                break;
            case Rendering.MailLink l:
                foreach (var inner in l.Content) AddInline(runs, inner, l.Target);
                break;
            case Rendering.MailImage { AltText: { Length: > 0 } alt }:
                runs.Add(new ComposedRun(alt, Link: link));
                break;
        }
    }

    public bool IsBlank => Paragraphs.All(p => string.IsNullOrWhiteSpace(p.PlainText));

    public string ToPlainText()
    {
        var text = new StringBuilder();
        var number = 0;
        foreach (var p in TrimTrailingBlank())
        {
            number = p.List == ComposedListKind.Numbered ? number + 1 : 0;
            var prefix = p.List switch
            {
                ComposedListKind.Bulleted => "• ",
                ComposedListKind.Numbered => $"{number}. ",
                _ => "",
            };
            text.Append(prefix);
            foreach (var r in p.Runs)
            {
                text.Append(r.Text.Replace("\n", "\r\n"));
                if (r.Link is { } link && !string.Equals(link, r.Text.Trim(), StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(link, "mailto:" + r.Text.Trim(), StringComparison.OrdinalIgnoreCase))
                    text.Append(" <").Append(link).Append('>');
            }

            text.Append("\r\n");
        }

        return text.ToString();
    }

    /// <summary>The body as HTML (a fragment: no html/body tags). Paragraphs are divs, as most mail apps write.</summary>
    public string ToHtml()
    {
        var html = new StringBuilder();
        ComposedListKind open = ComposedListKind.None;
        foreach (var p in TrimTrailingBlank())
        {
            if (p.List != open)
            {
                if (open != ComposedListKind.None) html.Append(open == ComposedListKind.Bulleted ? "</ul>" : "</ol>");
                if (p.List != ComposedListKind.None) html.Append(p.List == ComposedListKind.Bulleted ? "<ul>" : "<ol>");
                open = p.List;
            }

            var (start, end) = open == ComposedListKind.None ? ("<div>", "</div>") : ("<li>", "</li>");
            html.Append(start);
            if (string.IsNullOrEmpty(p.PlainText)) html.Append("<br>");
            foreach (var r in p.Runs) AppendRun(html, r);
            html.Append(end).Append('\n');
        }

        if (open != ComposedListKind.None) html.Append(open == ComposedListKind.Bulleted ? "</ul>" : "</ol>");
        return html.ToString();
    }

    private static void AppendRun(StringBuilder html, ComposedRun r)
    {
        if (r.Text.Length == 0) return;
        var text = WebUtility.HtmlEncode(r.Text).Replace("\t", "&emsp;").Replace("\n", "<br>");
        // Runs of spaces would collapse in HTML; keep every other one as a non-breaking space.
        text = text.Replace("  ", " &nbsp;");
        if (r.Bold) text = $"<b>{text}</b>";
        if (r.Italic) text = $"<i>{text}</i>";
        if (r.Underline) text = $"<u>{text}</u>";
        if (r.Strikethrough) text = $"<s>{text}</s>";
        if (r.Link is { } link && IsSafeLink(link)) text = $"<a href=\"{WebUtility.HtmlEncode(link)}\">{text}</a>";
        html.Append(text);
    }

    private static bool IsSafeLink(string link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeMailto);

    private IEnumerable<ComposedParagraph> TrimTrailingBlank()
    {
        var last = Paragraphs.Count - 1;
        while (last >= 0 && string.IsNullOrWhiteSpace(Paragraphs[last].PlainText) && Paragraphs[last].List == ComposedListKind.None) last--;
        return Paragraphs.Take(last + 1);
    }
}
