using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using WinUIMail.Core;

namespace WinUIMail.Views;

/// <summary>What Moth can show of an attachment by itself.</summary>
public enum PreviewKind
{
    None,
    Image,
    Pdf,
    Text,
}

/// <summary>
/// A window that shows an attachment inside Moth: pictures, PDFs (drawn page by page by Windows' own PDF reader) and
/// text files. Anything else offers to open in its usual app.
/// </summary>
public sealed class AttachmentPreviewWindow : Window
{
    private static readonly string[] ImageTypes = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".ico", ".heic", ".webp"];

    private static readonly string[] TextTypes =
    [
        ".txt", ".csv", ".log", ".json", ".xml", ".md", ".ini", ".cfg", ".yaml", ".yml", ".cs", ".py", ".js", ".ts", ".css",
        ".html", ".htm", ".sql", ".ps1", ".bat", ".sh", ".ics", ".vcf",
    ];

    /// <summary>Biggest text file shown in full; longer ones are cut there.</summary>
    private const int MaxTextChars = 500_000;

    /// <summary>Most PDF pages drawn (a very long PDF opens in its own app for the rest).</summary>
    private const uint MaxPdfPages = 50;

    private readonly AttachmentData _data;

    private AttachmentPreviewWindow(AttachmentData data)
    {
        _data = data;
        Title = $"{data.FileName} - Moth";
        SystemBackdrop = new MicaBackdrop();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(900, 1000));

        var open = new Button { Content = "Open in its app" };
        open.Click += async (_, _) => await OpenExternallyAsync(_data);
        var bar = new Grid { Padding = new Thickness(16, 8, 16, 8), ColumnSpacing = 12 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.Children.Add(new TextBlock
        {
            Text = data.FileName,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        });
        Grid.SetColumn(open, 1);
        bar.Children.Add(open);

        _body = new Grid();
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_body, 1);
        root.Children.Add(bar);
        root.Children.Add(_body);
        Content = root;
        App.Services.GetService(typeof(Services.AppSettings)).As<Services.AppSettings>()?.ApplyTheme(this);
    }

    private readonly Grid _body;

    /// <summary>Opens a preview window for the attachment.</summary>
    public static void Show(AttachmentData data)
    {
        var window = new AttachmentPreviewWindow(data);
        window.Activate();
        _ = window.FillAsync();
    }

    public static PreviewKind KindOf(string fileName, string contentType)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) || ImageTypes.Contains(extension)) return PreviewKind.Image;
        if (contentType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase) || extension == ".pdf") return PreviewKind.Pdf;
        if (contentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) || TextTypes.Contains(extension)) return PreviewKind.Text;
        return PreviewKind.None;
    }

    private async Task FillAsync()
    {
        var ring = new ProgressRing { IsActive = true, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _body.Children.Add(ring);
        try
        {
            UIElement content = KindOf(_data.FileName, _data.ContentType) switch
            {
                PreviewKind.Image => await ImageAsync(),
                PreviewKind.Pdf => await PdfAsync(),
                PreviewKind.Text => Text(),
                _ => Message($"Moth can't show {_data.FileName} itself. Use \u201COpen in its app\u201D."),
            };
            _body.Children.Clear();
            _body.Children.Add(content);
        }
        catch (Exception ex)
        {
            _body.Children.Clear();
            _body.Children.Add(Message($"Couldn't show this file: {ex.Message}. Use \u201COpen in its app\u201D."));
        }
    }

    private async Task<UIElement> ImageAsync()
    {
        var bitmap = new BitmapImage();
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(_data.Content.AsBuffer());
        stream.Seek(0);
        await bitmap.SetSourceAsync(stream);
        // Zoom with Ctrl+wheel or pinch.
        return new ScrollViewer
        {
            ZoomMode = ZoomMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new Image { Source = bitmap, Stretch = Stretch.Uniform, Margin = new Thickness(16) },
        };
    }

    private async Task<UIElement> PdfAsync()
    {
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(_data.Content.AsBuffer());
        stream.Seek(0);
        var pdf = await Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(stream);
        var pages = new StackPanel { Spacing = 16, Padding = new Thickness(16), HorizontalAlignment = HorizontalAlignment.Center };
        for (uint i = 0; i < Math.Min(pdf.PageCount, MaxPdfPages); i++)
        {
            using var page = pdf.GetPage(i);
            using var image = new InMemoryRandomAccessStream();
            // Drawn at twice the page size, so it stays sharp at 200% scaling.
            await page.RenderToStreamAsync(image, new Windows.Data.Pdf.PdfPageRenderOptions
            {
                DestinationWidth = (uint)Math.Max(1, page.Size.Width * 2),
            });
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(image);
            pages.Children.Add(new Border
            {
                Background = new SolidColorBrush(Microsoft.UI.Colors.White),
                Child = new Image { Source = bitmap, Width = page.Size.Width * 1.25, Stretch = Stretch.Uniform },
            });
        }

        if (pdf.PageCount > MaxPdfPages)
            pages.Children.Add(Message($"Showing the first {MaxPdfPages} of {pdf.PageCount} pages."));
        return new ScrollViewer { ZoomMode = ZoomMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Content = pages };
    }

    private UIElement Text()
    {
        var text = System.Text.Encoding.UTF8.GetString(_data.Content);
        if (text.Length > MaxTextChars) text = text[..MaxTextChars] + "\n\n(The rest is cut off here.)";
        return new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(16),
            Content = new TextBlock
            {
                Text = text,
                IsTextSelectionEnabled = true,
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            },
        };
    }

    private static TextBlock Message(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(24),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>Saves a copy in Moth's temporary folder and opens it with the app Windows picks. False if none could.</summary>
    public static async Task<bool> OpenExternallyAsync(AttachmentData data)
    {
        var temp = await Windows.Storage.ApplicationData.Current.TemporaryFolder.CreateFolderAsync("Attachments",
            Windows.Storage.CreationCollisionOption.OpenIfExists);
        var folder = await temp.CreateFolderAsync(Guid.NewGuid().ToString("N"));
        var file = await folder.CreateFileAsync(SafeName(data.FileName));
        await File.WriteAllBytesAsync(file.Path, data.Content);
        return await Windows.System.Launcher.LaunchFileAsync(file);
    }

    private static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return clean.Length == 0 ? "attachment" : clean;
    }
}

internal static class ServiceExtensions
{
    public static T? As<T>(this object? value) where T : class => value as T;
}
