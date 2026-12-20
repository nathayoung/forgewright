using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core.Appearance;
using WinUIMail.Core.Rendering;
using WinUIMail.Services;
using WinUIMail.ViewModels;

namespace WinUIMail.Views;

public sealed partial class MailPage : Page
{
    // Counts body changes, so a slow conversion for an earlier message never replaces a newer one.
    private int _renderVersion;

    public MailPage()
    {
        ViewModel = App.Services.GetRequiredService<MailListViewModel>();
        Shell = App.Services.GetRequiredService<ShellViewModel>();
        _settings = App.Services.GetRequiredService<AppSettings>();
        InitializeComponent();
        ApplyLayout();

        Loaded += (_, _) =>
        {
            ViewModel.PropertyChanged += ViewModel_PropertyChanged;
            _settings.ReadingPaneChanged += Settings_ReadingPaneChanged;
            ApplyLayout();
            _ = ShowHtmlAsync(ViewModel.BodyHtml);
        };
        Unloaded += (_, _) =>
        {
            ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
            _settings.ReadingPaneChanged -= Settings_ReadingPaneChanged;
        };
    }

    private readonly AppSettings _settings;

    public MailListViewModel ViewModel { get; }

    public ShellViewModel Shell { get; }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MailListViewModel.BodyHtml))
        {
            _ = ShowHtmlAsync(ViewModel.BodyHtml);
        }
        else if (e.PropertyName == nameof(MailListViewModel.HasSelection) && _settings.ReadingPane == ReadingPanePosition.Off)
        {
            // With the reading pane off, opening a message swaps the list for the message.
            ApplyLayout();
        }
    }

    private void Settings_ReadingPaneChanged(object? sender, EventArgs e) => ApplyLayout();

    /// <summary>
    /// Arranges the list and the reading pane for the reading pane setting:
    /// side by side (right), stacked (bottom), or one at a time (off).
    /// </summary>
    private void ApplyLayout()
    {
        var position = _settings.ReadingPane;
        PaneGrid.RowDefinitions.Clear();
        PaneGrid.ColumnDefinitions.Clear();

        switch (position)
        {
            case ReadingPanePosition.Bottom:
                PaneGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 160 });
                PaneGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                PaneGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star), MinHeight = 200 });
                Place(ListPane, 0, 0);
                Place(PaneDivider, 1, 0);
                Place(ReadingPane, 2, 0);
                PaneDivider.Width = double.NaN;
                PaneDivider.Height = 1;
                break;

            case ReadingPanePosition.Off:
                Place(ListPane, 0, 0);
                Place(PaneDivider, 0, 0);
                Place(ReadingPane, 0, 0);
                break;

            default:
                PaneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(380), MinWidth = 280 });
                PaneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                PaneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Place(ListPane, 0, 0);
                Place(PaneDivider, 0, 1);
                Place(ReadingPane, 0, 2);
                PaneDivider.Width = 1;
                PaneDivider.Height = double.NaN;
                break;
        }

        var off = position == ReadingPanePosition.Off;
        var reading = ViewModel.HasSelection;
        ListPane.Visibility = off && reading ? Visibility.Collapsed : Visibility.Visible;
        ReadingPane.Visibility = off && !reading ? Visibility.Collapsed : Visibility.Visible;
        PaneDivider.Visibility = off ? Visibility.Collapsed : Visibility.Visible;
        BackButton.Visibility = off ? Visibility.Visible : Visibility.Collapsed;

        PaneRightItem.IsChecked = position == ReadingPanePosition.Right;
        PaneBottomItem.IsChecked = position == ReadingPanePosition.Bottom;
        PaneOffItem.IsChecked = off;
    }

    private static void Place(FrameworkElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
    }

    private void ReadingPaneItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<ReadingPanePosition>(tag, out var position))
        {
            _settings.ReadingPane = position;
        }
    }

    /// <summary>Reading pane off: closes the message and shows the list again.</summary>
    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        var message = ViewModel.SelectedMessage;
        ViewModel.SelectedMessage = null;
        if (message is not null) MessageList.ScrollIntoView(message);
    }

    /// <summary>
    /// Shows an HTML body as native WinUI text and pictures. The HTML is converted on a
    /// background thread, then drawn; if another message was picked meanwhile, the result is dropped.
    /// </summary>
    private async Task ShowHtmlAsync(string? html)
    {
        var version = ++_renderVersion;
        HtmlBodyHost.Child = null;
        if (html is null) return;

        try
        {
            var document = await Task.Run(() => MailHtmlConverter.Convert(html));
            if (version != _renderVersion) return;

            HtmlBodyHost.Child = document.IsEmpty
                ? MailBodyRenderer.PlainText(ViewModel.BodyText is { Length: > 0 } text ? text : "(This message has no text.)")
                : new MailBodyRenderer(OpenExternallyAsync).Render(document);
            HtmlScroller.ChangeView(null, 0, null, disableAnimation: true);
        }
        catch (Exception ex)
        {
            if (version != _renderVersion) return;
            HtmlBodyHost.Child = MailBodyRenderer.PlainText(ViewModel.BodyText ?? string.Empty);
            ViewModel.ErrorMessage = $"Couldn't show this message's formatting: {ex.Message}";
        }
    }

    /// <summary>
    /// Saves the message's HTML to Moth's temporary folder and opens it in the default browser,
    /// for the odd newsletter that needs a full web layout. The saved copy carries the same
    /// lock as before (no scripts, no remote pictures), so opening it doesn't tell the sender.
    /// </summary>
    private async void OpenInBrowser_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.BodyHtml is not { } html) return;
        try
        {
            var folder = Windows.Storage.ApplicationData.Current.TemporaryFolder;
            var file = await folder.CreateFileAsync("Moth message.html", Windows.Storage.CreationCollisionOption.ReplaceExisting);
            await Windows.Storage.FileIO.WriteTextAsync(file, HtmlBodyFrame.Wrap(html));
            if (!await Windows.System.Launcher.LaunchFileAsync(file))
                ViewModel.ErrorMessage = "Couldn't open your web browser.";
        }
        catch (Exception ex)
        {
            ViewModel.ErrorMessage = $"Couldn't open this message in the browser: {ex.Message}";
        }
    }

    private static async Task OpenExternallyAsync(string uri)
    {
        if (Uri.TryCreate(uri, UriKind.Absolute, out var target) &&
            (target.Scheme == Uri.UriSchemeHttps || target.Scheme == Uri.UriSchemeHttp || target.Scheme == Uri.UriSchemeMailto))
        {
            await Windows.System.Launcher.LaunchUriAsync(target);
        }
    }
}
