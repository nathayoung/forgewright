namespace WinUIMail.Core.Rendering;

/// <summary>
/// An email body turned into simple building blocks (paragraphs, tables, rules) that the app
/// draws with native WinUI controls. Made by <see cref="MailHtmlConverter"/>; holds no UI types,
/// so it can be built off the UI thread and tested on any OS.
/// </summary>
public sealed record MailDocument(IReadOnlyList<MailBlock> Blocks, bool WasTruncated = false)
{
    public static MailDocument Empty { get; } = new([]);

    /// <summary>True when there is nothing to show: no text and no images.</summary>
    public bool IsEmpty => !Blocks.Any(HasContent);

    private static bool HasContent(MailBlock block) => block switch
    {
        MailParagraph p => p.Inlines.Any(HasContent),
        MailTable t => t.Rows.Any(r => r.Cells.Any(c => c.Blocks.Any(HasContent))),
        _ => false,
    };

    private static bool HasContent(MailInline inline) => inline switch
    {
        MailText t => !string.IsNullOrWhiteSpace(t.Text),
        MailLink l => l.Content.Any(HasContent),
        MailImage => true,
        _ => false,
    };
}

/// <summary>One block of the body, drawn one under the other.</summary>
public abstract record MailBlock;

/// <summary>A paragraph, heading or list item.</summary>
/// <param name="Inlines">The text, links and images in it.</param>
/// <param name="Heading">1 to 6 for headings, 0 for ordinary text.</param>
/// <param name="Indent">How many levels in (lists and quotes).</param>
/// <param name="QuoteDepth">How many quotes deep (a reply's quoted earlier message).</param>
/// <param name="Marker">"•" or "3." for list items, otherwise null.</param>
/// <param name="Alignment">Left, centered or right.</param>
/// <param name="Preformatted">Kept exactly as typed, in a fixed-width font.</param>
/// <param name="SpaceAfter">Leaves a gap below, like a paragraph; false for lines in a div.</param>
public sealed record MailParagraph(
    IReadOnlyList<MailInline> Inlines,
    int Heading = 0,
    int Indent = 0,
    int QuoteDepth = 0,
    string? Marker = null,
    MailAlignment Alignment = MailAlignment.Left,
    bool Preformatted = false,
    bool SpaceAfter = true) : MailBlock;

/// <summary>A horizontal line.</summary>
public sealed record MailRule(int Indent = 0) : MailBlock;

/// <summary>A real table of data (a layout table is flattened into its cells instead).</summary>
public sealed record MailTable(IReadOnlyList<MailTableRow> Rows, int Indent = 0) : MailBlock
{
    public int ColumnCount => Rows.Count == 0 ? 0 : Rows.Max(r => r.Cells.Sum(c => c.ColumnSpan));
}

public sealed record MailTableRow(IReadOnlyList<MailTableCell> Cells);

public sealed record MailTableCell(IReadOnlyList<MailBlock> Blocks, int ColumnSpan = 1, bool IsHeader = false);

public enum MailAlignment { Left, Center, Right }

/// <summary>Something inside a paragraph.</summary>
public abstract record MailInline;

[Flags]
public enum MailTextStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Underline = 4,
    Strikethrough = 8,
    Monospace = 16,
}

public sealed record MailText(string Text, MailTextStyle Style = MailTextStyle.None) : MailInline;

public sealed record MailLineBreak : MailInline
{
    public static MailLineBreak Instance { get; } = new();
}

/// <summary>A link. <paramref name="Target"/> is always http, https or mailto.</summary>
public sealed record MailLink(string Target, IReadOnlyList<MailInline> Content) : MailInline;

/// <summary>
/// An image. Embedded images carry their bytes. Remote images (loaded from the sender's server,
/// which tells the sender you opened the mail) show only their description, unless the person allowed them.
/// </summary>
public sealed record MailImage(byte[]? Data, string? RemoteUrl, string? AltText, int? Width, int? Height) : MailInline
{
    public bool IsRemote => Data is null;
}
