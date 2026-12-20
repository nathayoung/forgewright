using System.Text;
using System.Text.RegularExpressions;

namespace WinUIMail.Core.Rendering;

/// <summary>
/// The text "Read aloud" speaks for a message: who it is from, the subject, then the body without the quoted
/// earlier messages of a reply (those are usually already read, and long).
/// </summary>
public static partial class SpokenText
{
    public static string For(string from, string subject, string body)
    {
        var text = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(from)) text.Append(Sentence("From " + from.Trim())).Append('\n');
        if (!string.IsNullOrWhiteSpace(subject)) text.Append(Sentence(subject.Trim())).Append("\n\n");
        text.Append(body.Trim());
        return text.ToString().Trim();
    }

    /// <summary>Ends with a full stop (so the voice pauses) unless it already ends in punctuation.</summary>
    private static string Sentence(string s) => s.Length > 0 && char.IsPunctuation(s[^1]) ? s : s + ".";

    /// <summary>The words of an HTML body: paragraphs and table cells in order, quoted text left out.</summary>
    public static string FromDocument(MailDocument document)
    {
        var text = new StringBuilder();
        foreach (var block in document.Blocks) AppendBlock(text, block);
        return Tidy(text.ToString());
    }

    /// <summary>A plain-text body without its "&gt;" quoted lines.</summary>
    public static string FromPlainText(string body)
    {
        var lines = body.ReplaceLineEndings("\n").Split('\n').Where(l => !l.TrimStart().StartsWith('>'));
        return Tidy(string.Join('\n', lines));
    }

    private static void AppendBlock(StringBuilder text, MailBlock block)
    {
        switch (block)
        {
            case MailParagraph { QuoteDepth: > 0 }:
                return;
            case MailParagraph p:
                foreach (var inline in p.Inlines) AppendInline(text, inline);
                text.Append('\n');
                if (p.SpaceAfter) text.Append('\n');
                return;
            case MailTable t:
                foreach (var cell in t.Rows.SelectMany(r => r.Cells))
                foreach (var inner in cell.Blocks)
                    AppendBlock(text, inner);
                return;
        }
    }

    private static void AppendInline(StringBuilder text, MailInline inline)
    {
        switch (inline)
        {
            case MailText t:
                text.Append(t.Text);
                break;
            case MailLineBreak:
                text.Append('\n');
                break;
            case MailLink l:
                foreach (var inner in l.Content) AppendInline(text, inner);
                break;
            // Pictures are skipped: alt text like "spacer" or "logo" is noise when spoken.
        }
    }

    /// <summary>Collapses runs of spaces and blank lines, which speech engines read as long pauses.</summary>
    private static string Tidy(string text)
    {
        text = SpacesRegex().Replace(text, " ");
        text = BlankLinesRegex().Replace(text, "\n\n");
        return string.Join('\n', text.Split('\n').Select(l => l.Trim())).Trim();
    }

    [GeneratedRegex(@"[ \t\u00A0]+")]
    private static partial Regex SpacesRegex();

    [GeneratedRegex(@"\n\s*\n(\s*\n)+")]
    private static partial Regex BlankLinesRegex();
}
