using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using WinUIMail.Core.Rendering;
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
        InitializeComponent();

        Loaded += (_, _) =>
        {
            ViewModel.PropertyChanged += ViewModel_PropertyChanged;
            _ = ShowHtmlAsync(ViewModel.BodyHtml);
        };
        Unloaded += (_, _) => ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
    }

    public MailListViewModel ViewModel { get; }

    public ShellViewModel Shell { get; }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MailListViewModel.BodyHtml))
        {
            _ = ShowHtmlAsync(ViewModel.BodyHtml);
        }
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
        core.NewWindowRequested += Core_NewWindowRequested;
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
