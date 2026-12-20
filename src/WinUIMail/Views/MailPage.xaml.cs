using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using WinUIMail.Core.Appearance;
using WinUIMail.Core.Rendering;
using WinUIMail.Services;
using WinUIMail.ViewModels;

namespace WinUIMail.Views;

public sealed partial class MailPage : Page
{
    // WebView2's NavigateToString limit is 2 MB; larger HTML bodies fall back to the plain text.
    private const int MaxHtmlLength = 1_500_000;

    private Task? _webViewReady;
    private bool _allowNextNavigation;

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

    private async Task ShowHtmlAsync(string? html)
    {
        try
        {
            await (_webViewReady ??= SetUpWebViewAsync());
            var page = html is null ? HtmlBodyFrame.Wrap(string.Empty) : HtmlBodyFrame.Wrap(html);
            if (page.Length > MaxHtmlLength)
            {
                page = HtmlBodyFrame.Wrap("<p>This message is too large to show here.</p>");
            }

            // Hidden until this page has drawn (see Core_NavigationCompleted).
            BodyWebView.Opacity = 0;
            _allowNextNavigation = true;
            BodyWebView.NavigateToString(page);
        }
        catch (Exception ex)
        {
            // WebView2 runtime missing or failed to start: show the text instead.
            ViewModel.ErrorMessage = $"Couldn't show this message's formatting: {ex.Message}";
        }
    }

    private async Task SetUpWebViewAsync()
    {
        // Mail is shown on white (color-scheme light), so the view's own background is white too.
        Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR", "FFFFFFFF");
        await BodyWebView.EnsureCoreWebView2Async();
        var core = BodyWebView.CoreWebView2;

        // Mail is untrusted content: no scripts, no pop-ups, no dev tools, no web messaging.
        core.Settings.IsScriptEnabled = false;
        core.Settings.AreDefaultScriptDialogsEnabled = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;

        core.NavigationStarting += Core_NavigationStarting;
        core.NavigationCompleted += Core_NavigationCompleted;
        core.NewWindowRequested += Core_NewWindowRequested;
    }

    /// <summary>The message has drawn: show the web view (it starts hidden to avoid a black flash).</summary>
    private void Core_NavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        BodyWebView.Opacity = 1;
    }

    /// <summary>Only our own NavigateToString loads in the view; clicked links open in the default browser.</summary>
    private void Core_NavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (_allowNextNavigation)
        {
            _allowNextNavigation = false;
            return;
        }

        args.Cancel = true;
        if (args.IsUserInitiated) _ = OpenExternallyAsync(args.Uri);
    }

    private void Core_NewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        if (args.IsUserInitiated) _ = OpenExternallyAsync(args.Uri);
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
