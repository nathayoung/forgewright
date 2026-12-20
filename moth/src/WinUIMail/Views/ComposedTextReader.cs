using Microsoft.UI.Text;
using WinUIMail.Core.Sending;

namespace WinUIMail.Views;

/// <summary>
/// Reads the new mail window's RichEditBox into <see cref="ComposedText"/>: paragraph by paragraph, and within each,
/// run by run of the same formatting (bold, italic, underline, strikethrough, link).
/// </summary>
public static class ComposedTextReader
{
    public static ComposedText Read(RichEditTextDocument document)
    {
        var story = document.GetRange(0, TextConstants.MaxUnitCount);
        var storyEnd = story.EndPosition;
        var paragraphs = new List<ComposedParagraph>();
        var start = 0;
        while (start < storyEnd)
        {
            var paragraph = document.GetRange(start, start);
            paragraph.Expand(TextRangeUnit.Paragraph);
            var end = Math.Max(paragraph.EndPosition, start + 1);
            var list = paragraph.ParagraphFormat.ListType switch
            {
                MarkerType.Bullet => ComposedListKind.Bulleted,
                MarkerType.None or MarkerType.Undefined => ComposedListKind.None,
                _ => ComposedListKind.Numbered,
            };

            var runs = new List<ComposedRun>();
            var position = start;
            while (position < end)
            {
                var run = document.GetRange(position, position);
                run.Expand(TextRangeUnit.CharacterFormat);
                var runEnd = Math.Clamp(run.EndPosition, position + 1, end);
                var piece = document.GetRange(position, runEnd);
                piece.GetText(TextGetOptions.None, out var text);
                // \r ends the paragraph; \v is Shift+Enter (a line break inside it).
                text = text.Replace("\r", string.Empty).Replace('\v', '\n');
                if (text.Length > 0)
                {
                    var format = piece.CharacterFormat;
                    runs.Add(new ComposedRun(text,
                        Bold: format.Bold == FormatEffect.On,
                        Italic: format.Italic == FormatEffect.On,
                        Underline: format.Underline is not (UnderlineType.None or UnderlineType.Undefined),
                        Strikethrough: format.Strikethrough == FormatEffect.On,
                        Link: LinkOf(piece)));
                }

                position = runEnd;
            }

            paragraphs.Add(new ComposedParagraph(runs, list));
            start = end;
        }

        return new ComposedText(paragraphs);
    }

    /// <summary>The link target of a range, which RichEdit keeps in quotes ("https://...").</summary>
    private static string? LinkOf(ITextRange range)
    {
        var link = range.Link?.Trim();
        if (string.IsNullOrEmpty(link)) return null;
        link = link.Trim('"');
        return link.Length == 0 ? null : link;
    }
}

/// <summary>Puts <see cref="ComposedText"/> into the editor (a reopened draft, or a signature), formatting included.</summary>
public static class ComposedTextWriter
{
    public static void Write(RichEditTextDocument document, ComposedText text, float listIndent)
    {
        document.SetText(TextSetOptions.None, string.Empty);
        var position = 0;
        for (var i = 0; i < text.Paragraphs.Count; i++)
        {
            var paragraph = text.Paragraphs[i];
            var start = position;
            foreach (var run in paragraph.Runs)
            {
                if (run.Text.Length == 0) continue;
                var range = document.GetRange(position, position);
                range.SetText(TextSetOptions.None, run.Text.Replace('\n', '\v'));
                var format = range.CharacterFormat;
                format.Bold = run.Bold ? FormatEffect.On : FormatEffect.Off;
                format.Italic = run.Italic ? FormatEffect.On : FormatEffect.Off;
                format.Underline = run.Underline ? UnderlineType.Single : UnderlineType.None;
                format.Strikethrough = run.Strikethrough ? FormatEffect.On : FormatEffect.Off;
                if (run.Link is { } link) range.Link = $"\"{link}\"";
                position = range.EndPosition;
            }

            if (i < text.Paragraphs.Count - 1)
            {
                var end = document.GetRange(position, position);
                end.SetText(TextSetOptions.None, "\r");
                position = end.EndPosition;
            }

            if (paragraph.List != ComposedListKind.None)
            {
                var format = document.GetRange(start, start).ParagraphFormat;
                format.ListType = paragraph.List == ComposedListKind.Bulleted ? MarkerType.Bullet : MarkerType.Arabic;
                format.ListStyle = MarkerStyle.Period;
                format.SetIndents(-listIndent, listIndent * 1.5f, 0);
            }
        }

        // New text typed after the last run starts plain.
        var caret = document.GetRange(position, position);
        caret.CharacterFormat.Bold = FormatEffect.Off;
        caret.CharacterFormat.Italic = FormatEffect.Off;
        caret.CharacterFormat.Underline = UnderlineType.None;
        caret.CharacterFormat.Strikethrough = FormatEffect.Off;
        document.Selection.SetRange(0, 0);
    }
}
