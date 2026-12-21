using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using WinUIMail.Core.Rendering;

namespace WinUIMail.Views;

/// <summary>
/// Draws a <see cref="MailDocument"/> (an email converted from HTML in the core library) with
/// plain WinUI controls: RichTextBlock for text, links and pictures, Grid for tables. Text uses
/// the app's theme colors, so mail follows light and dark mode.
/// </summary>
internal sealed class MailBodyRenderer(Func<string, Task> openLink, double textScale = 1.0, RemoteImageLoader? pictures = null)
{
    private const double IndentStep = 24;
    private const double QuoteStep = 14;
    private static readonly FontFamily MonospaceFont = new("Cascadia Mono, Consolas, Courier New");

    private readonly List<Image> _images = [];

    /// <summary>A selectable block of plain text, for empty or failed HTML bodies.</summary>
    public static UIElement PlainText(string text) =>
        new TextBlock { Text = text, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap };

    public UIElement Render(MailDocument document)
    {
        var root = RenderBlocks(document.Blocks);
        if (document.WasTruncated)
        {
            root.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Informational,
                Message = "This message is very long. Use Open in browser to read the rest.",
                Margin = new Thickness(0, 12, 0, 0),
            });
        }

        // Pictures never grow wider than the reading pane.
        root.SizeChanged += (_, e) =>
        {
            foreach (var image in _images) image.MaxWidth = Math.Max(16, e.NewSize.Width - 4);
        };
        return root;
    }

    private StackPanel RenderBlocks(IReadOnlyList<MailBlock> blocks)
    {
        var panel = new StackPanel();
        RichTextBlock? text = null;
        var textQuote = -1;

        foreach (var block in blocks)
        {
            switch (block)
            {
                case MailParagraph p:
                    // Paragraphs in a row share one text box, so they can be selected together.
                    if (text is null || textQuote != p.QuoteDepth)
                    {
                        text = NewTextBox();
                        textQuote = p.QuoteDepth;
                        panel.Children.Add(Quoted(text, p.QuoteDepth));
                    }
                    text.Blocks.Add(RenderParagraph(p));
                    break;

                case MailRule rule:
                    text = null;
                    panel.Children.Add(new Border
                    {
                        Height = 1,
                        Margin = new Thickness(rule.Indent * IndentStep, 8, 0, 8),
                        Background = ThemeBrush("DividerStrokeColorDefaultBrush"),
                    });
                    break;

                case MailTable table:
                    text = null;
                    panel.Children.Add(RenderTable(table));
                    break;
            }
        }
        return panel;
    }

    private static RichTextBlock NewTextBox() => new()
    {
        IsTextSelectionEnabled = true,
        TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>Quoted text (an earlier message in a reply) gets a bar on its left and dimmer text.</summary>
    private static FrameworkElement Quoted(RichTextBlock text, int depth)
    {
        if (depth == 0) return text;
        text.Foreground = ThemeBrush("TextFillColorSecondaryBrush");
        FrameworkElement result = text;
        for (var i = 0; i < Math.Min(depth, 6); i++)
        {
            result = new Border
            {
                Child = result,
                BorderBrush = ThemeBrush("ControlStrongStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(2, 0, 0, 0),
                Padding = new Thickness(12, 0, 0, 0),
            };
        }
        ((Border)result).Margin = new Thickness(0, 0, 0, 12);
        return result;
    }

    private Paragraph RenderParagraph(MailParagraph p)
    {
        var paragraph = new Paragraph
        {
            TextAlignment = p.Alignment switch
            {
                MailAlignment.Center => TextAlignment.Center,
                MailAlignment.Right => TextAlignment.Right,
                _ => TextAlignment.Left,
            },
            Margin = new Thickness(p.Indent * IndentStep, 0, 0, p.SpaceAfter ? 12 : 0),
        };

        if (p.Heading > 0)
        {
            // Headings keep their size relative to the body text (Settings > Reading text size).
            paragraph.FontSize = Math.Round(textScale * (p.Heading switch { 1 => 26, 2 => 21, 3 => 18, _ => 15 }));
            paragraph.FontWeight = FontWeights.SemiBold;
            paragraph.Margin = new Thickness(paragraph.Margin.Left, 4, 0, paragraph.Margin.Bottom);
        }

        if (p.Marker is { } marker)
        {
            // A hanging marker: "•" or "3." sits to the left of the item's text.
            paragraph.TextIndent = -IndentStep * 0.75;
            paragraph.Inlines.Add(new Run { Text = marker + "\u00A0\u00A0" });
        }

        AddInlines(paragraph.Inlines, p.Inlines);
        return paragraph;
    }

    private void AddInlines(InlineCollection target, IEnumerable<MailInline> inlines, string? linkTarget = null)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case MailText t:
                    target.Add(RenderRun(t));
                    break;

                case MailLineBreak:
                    target.Add(new LineBreak());
                    break;

                case MailLink link:
                    AddLink(target, link);
                    break;

                case MailImage image:
                    target.Add(RenderImage(image, linkTarget));
                    break;
            }
        }
    }

    /// <summary>
    /// A WinUI Hyperlink can only hold text, so a picture inside a link is drawn between
    /// pieces of the link as a clickable picture of its own.
    /// </summary>
    private void AddLink(InlineCollection target, MailLink link)
    {
        Hyperlink? current = null;
        foreach (var inline in link.Content)
        {
            if (inline is MailImage image)
            {
                current = null;
                target.Add(RenderImage(image, link.Target));
                continue;
            }

            if (current is null)
            {
                current = new Hyperlink();
                var url = link.Target;
                current.Click += (_, _) => _ = openLink(url);
                ToolTipService.SetToolTip(current, url);
                target.Add(current);
            }

            if (inline is MailLineBreak) current.Inlines.Add(new LineBreak());
            else if (inline is MailText t) current.Inlines.Add(RenderRun(t));
        }
    }

    private static Run RenderRun(MailText t)
    {
        var run = new Run { Text = t.Text };
        if (t.Style.HasFlag(MailTextStyle.Bold)) run.FontWeight = FontWeights.SemiBold;
        if (t.Style.HasFlag(MailTextStyle.Italic)) run.FontStyle = Windows.UI.Text.FontStyle.Italic;
        if (t.Style.HasFlag(MailTextStyle.Monospace)) run.FontFamily = MonospaceFont;

        var decorations = Windows.UI.Text.TextDecorations.None;
        if (t.Style.HasFlag(MailTextStyle.Underline)) decorations |= Windows.UI.Text.TextDecorations.Underline;
        if (t.Style.HasFlag(MailTextStyle.Strikethrough)) decorations |= Windows.UI.Text.TextDecorations.Strikethrough;
        if (decorations != Windows.UI.Text.TextDecorations.None) run.TextDecorations = decorations;
        return run;
    }

    /// <summary>
    /// An embedded picture is drawn from its bytes. A remote picture is downloaded
    /// only when the person allowed this message's pictures (it tells the sender you opened the mail); else its
    /// description shows in its place.
    /// </summary>
    private Inline RenderImage(MailImage image, string? linkTarget)
    {
        if (image.Data is null && (pictures is null || RemoteImages.Loadable(image.RemoteUrl) is null))
        {
            return new Run
            {
                Text = $"[{image.AltText}]",
                Foreground = ThemeBrush("TextFillColorTertiaryBrush"),
            };
        }

        var picture = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
        if (image.Width is { } w) picture.Width = w;
        if (image.Height is { } h && image.Width is null) picture.Height = h;
        if (image.AltText is { } alt) Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(picture, alt);
        _images.Add(picture);

        UIElement content = picture;
        if (linkTarget is not null)
        {
            var button = new HyperlinkButton { Content = picture, Padding = new Thickness(0) };
            button.Click += (_, _) => _ = openLink(linkTarget);
            ToolTipService.SetToolTip(button, linkTarget);
            content = button;
        }

        var container = new InlineUIContainer { Child = content };
        _ = image.Data is { } data ? LoadAsync(picture, data) : LoadRemoteAsync(container, picture, image);
        return container;
    }

    /// <summary>Downloads an allowed picture; its description shows when that fails.</summary>
    private async Task LoadRemoteAsync(InlineUIContainer container, Image picture, MailImage image)
    {
        if (await pictures!.GetAsync(image.RemoteUrl!) is { } loaded) await LoadAsync(picture, loaded.Data);
        if (picture.Source is BitmapImage { PixelWidth: > 2, PixelHeight: > 2 }) return;

        picture.Visibility = Visibility.Collapsed; // failed, or a tracking pixel that didn't give its size
        if (picture.Source is null && image.AltText is { } alt)
        {
            container.Child = new TextBlock
            {
                Text = $"[{alt}]",
                Foreground = ThemeBrush("TextFillColorTertiaryBrush"),
                TextWrapping = TextWrapping.Wrap,
            };
        }
    }

    private static async Task LoadAsync(Image picture, byte[] data)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(data.AsBuffer());
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            picture.Source = bitmap;
        }
        catch (Exception)
        {
            // Not a picture Windows can read: leave the space empty.
            picture.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>
    /// A real data table: a grid with thin lines between cells. Wide tables scroll sideways
    /// instead of squeezing their columns.
    /// </summary>
    private UIElement RenderTable(MailTable table)
    {
        var grid = new Grid
        {
            BorderBrush = ThemeBrush("DividerStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1, 1, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        for (var c = 0; c < table.ColumnCount; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        for (var r = 0; r < table.Rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var column = 0;
            foreach (var cell in table.Rows[r].Cells)
            {
                if (column >= table.ColumnCount) break;
                var content = RenderBlocks(cell.Blocks);
                content.MaxWidth = 480;
                var border = new Border
                {
                    Child = content,
                    Padding = new Thickness(8, 4, 8, 4),
                    BorderBrush = ThemeBrush("DividerStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(0, 0, 1, 1),
                };
                if (cell.IsHeader) border.Background = ThemeBrush("SubtleFillColorSecondaryBrush");
                Grid.SetRow(border, r);
                Grid.SetColumn(border, column);
                Grid.SetColumnSpan(border, Math.Min(cell.ColumnSpan, table.ColumnCount - column));
                grid.Children.Add(border);
                column += cell.ColumnSpan;
            }
        }

        return new ScrollViewer
        {
            Content = grid,
            HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(table.Indent * IndentStep, 0, 0, 12),
        };
    }

    private static Brush ThemeBrush(string key) => (Brush)Application.Current.Resources[key];
}
