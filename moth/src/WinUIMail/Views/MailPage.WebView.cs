using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using WinUIMail.Core.Appearance;
using WinUIMail.Core.Rendering;

namespace WinUIMail.Views;

/// <summary>
/// The optional Edge-engine reading pane (Settings > Reading > "Show formatted email with").
/// The WebView2 is made only when that choice is on and a formatted message is opened, and closed
/// again when the choice goes back to Moth's own drawing or the page is left, so with the default
/// setting no Edge process ever starts.
/// <para>
/// Mail is untrusted, so the view is locked down the same way it was before native drawing:
/// a Content-Security-Policy (HtmlBodyFrame) blocks scripts and anything remote; scripts, dev tools,
/// pop-ups and autofill are also switched off in the engine; every request that isn't part of the
/// message itself is refused; and clicked links open in the default browser instead of in the pane.
/// </para>
/// </summary>
public sealed partial class MailPage
{
    private WebView2? _webView;
    private Task? _webViewReady;
    private bool _allowNextNavigation;

    private bool UseWebView => _settings.MessageRenderer == MessageRenderer.WebView;

    private void Settings_MessageRendererChanged(object? sender, EventArgs e)
    {
        if (!UseWebView) CloseWebView();
        _ = ShowHtmlAsync(ViewModel.BodyHtml);
    }

    private void ShowNativeBody()
    {
        WebHost.Visibility = Visibility.Collapsed;
        HtmlScroller.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// Shows the message in the WebView2. False when it can't (larger than the size chosen in Settings, or the WebView2 runtime is
    /// missing or failed to start); the caller then draws it natively.
    /// </summary>
    private async Task<bool> ShowInWebViewAsync(string html, int version)
    {
        var page = HtmlBodyFrame.Wrap(html, _settings.ReadingTextSize.Scale());
        // Settings > Reading picks the largest size (WebView2's own limit is about 2 MB); bigger messages are drawn natively.
        if (page.Length > _settings.WebViewMaxKb * 1000) return false;

        try
        {
            var webView = EnsureWebView();
            await (_webViewReady ??= SetUpWebViewAsync(webView));
            if (version != _renderVersion || !ReferenceEquals(webView, _webView)) return true;

            HtmlScroller.Visibility = Visibility.Collapsed;
            WebHost.Visibility = Visibility.Visible;

            // Hidden until this page has drawn (see Core_NavigationCompleted), so the last message doesn't flash.
            webView.Opacity = 0;
            _allowNextNavigation = true;
            webView.NavigateToString(page);
            return true;
        }
        catch (Exception ex)
        {
            CloseWebView();
            ViewModel.ErrorMessage = $"Couldn't start the Edge engine, so Moth drew this message itself. ({ex.Message})";
            return false;
        }
    }

    private WebView2 EnsureWebView()
    {
        if (_webView is not null) return _webView;
        _webView = new WebView2 { Opacity = 0 };
        WebHost.Children.Add(_webView);
        return _webView;
    }

    private async Task SetUpWebViewAsync(WebView2 webView)
    {
        // Mail is shown on white (color-scheme light), so the view's own background is white too.
        Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR", "FFFFFFFF");
        await webView.EnsureCoreWebView2Async();
        var core = webView.CoreWebView2;

        // Mail is untrusted content: no scripts, no pop-ups, no dev tools, no web messaging.
        core.Settings.IsScriptEnabled = false;
        core.Settings.AreDefaultScriptDialogsEnabled = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = true; // copy and select all

        core.NavigationStarting += Core_NavigationStarting;
        core.NewWindowRequested += Core_NewWindowRequested;
        core.NavigationCompleted += Core_NavigationCompleted;

        // A second lock behind the page's policy: refuse anything fetched from the network.
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, args) =>
        {
            var uri = args.Request.Uri;
            if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return;
            args.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked by Moth", "");
        };
    }

    /// <summary>Closes the WebView2, which ends its Edge processes and gives their memory back.</summary>
    private void CloseWebView()
    {
        if (_webView is null) return;
        var webView = _webView;
        _webView = null;
        _webViewReady = null;
        WebHost.Children.Clear();
        WebHost.Visibility = Visibility.Collapsed;
        HtmlScroller.Visibility = Visibility.Visible;
        try
        {
            webView.Close();
        }
        catch (Exception)
        {
            // Already closed or never started.
        }
    }

    /// <summary>The message has drawn: show the web view (it starts hidden to avoid a flash of the last one).</summary>
    private void Core_NavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (_webView is { } webView) webView.Opacity = 1;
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
}
