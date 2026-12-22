using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Moth.Core.Appearance;
using Moth.Core.Rendering;

namespace Moth.Views;

/// <summary>
/// The optional Edge-engine reading pane (Settings > Reading > "Show formatted email with").
/// The WebView2 is made only when that choice is on, as soon as the mail page has loaded, and closed
/// again when the choice goes back to Moth's own drawing or the page is left, so with the default
/// setting no Edge process ever starts.
/// <para>
/// Mail is untrusted, so the view is locked down the same way it was before native drawing:
/// a Content-Security-Policy (HtmlBodyFrame) blocks scripts and anything remote; scripts, dev tools,
/// pop-ups and autofill are also switched off in the engine; every request that isn't part of the
/// message itself is refused (pictures the person allowed are downloaded by Moth, not by the engine);
/// and clicked links open in the default browser instead of in the pane.
/// </para>
/// </summary>
public sealed partial class MailPage
{
    private WebView2? _webView;
    private Task? _webViewReady;
    private bool _allowNextNavigation;

    /// <summary>The pictures the page in the web view may ask Moth for; null when they are blocked.</summary>
    private (int Version, RemoteImageLoader Loader, IReadOnlyList<string> Addresses)? _webPictures;

    private bool UseWebView => _settings.MessageRenderer == MessageRenderer.WebView;

    private void Settings_MessageRendererChanged(object? sender, EventArgs e)
    {
        if (!UseWebView) CloseWebView();
        _ = ShowHtmlAsync(ViewModel.BodyHtml);
        WarmUpWebView();
    }

    /// <summary>
    /// Starts the Edge engine before any message is opened (the page calls this once it has loaded), so the first
    /// message doesn't wait for the engine to start; it is closed again when the page is left, as before.
    /// Does nothing unless the Edge choice is on, or when the engine is already starting.
    /// </summary>
    private async void WarmUpWebView()
    {
        if (!UseWebView || _webViewReady is not null) return;
        try
        {
            await (_webViewReady = SetUpWebViewAsync(EnsureWebView()));
        }
        catch (Exception)
        {
            // Reported when a message is opened: ShowInWebViewAsync waits for the same start and says what went wrong.
        }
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
    private async Task<bool> ShowInWebViewAsync(string html, int version, RemoteImageLoader? pictures)
    {
        // Allowed pictures point at Moth's made-up site; Moth downloads them itself when the page asks for them.
        var addresses = new List<string>();
        if (pictures is not null)
        {
            html = await Task.Run(() => RemoteImages.Replace(html, address =>
            {
                addresses.Add(address);
                return $"{RemoteImages.PlaceholderOrigin}/{version}/{addresses.Count - 1}";
            }));
            if (version != _renderVersion) return true;
        }

        var page = HtmlBodyFrame.Wrap(html, _settings.ReadingTextSize.Scale(), pictures is not null);
        // Settings > Reading picks the largest size (WebView2's own limit is about 2 MB); bigger messages are drawn natively.
        if (page.Length > _settings.WebViewMaxKb * 1000) return false;

        try
        {
            var webView = EnsureWebView();
            await (_webViewReady ??= SetUpWebViewAsync(webView));
            if (version != _renderVersion || !ReferenceEquals(webView, _webView)) return true;

            HtmlScroller.Visibility = Visibility.Collapsed;
            WebHost.Visibility = Visibility.Visible;

            await SetWebViewThemeAsync(webView, PaneTheme == ElementTheme.Dark);
            if (version != _renderVersion || !ReferenceEquals(webView, _webView)) return true;

            // Hidden until this page has drawn (see Core_NavigationCompleted), so the last message doesn't flash.
            webView.Opacity = 0;
            _allowNextNavigation = true;
            _webPictures = pictures is null ? null : (version, pictures, addresses);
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
        // Mail is written for a white page; in dark mode the engine darkens that too (SetWebViewThemeAsync).
        webView.DefaultBackgroundColor = Microsoft.UI.Colors.White;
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
        core.WebResourceRequested += async (_, args) =>
        {
            var uri = args.Request.Uri;
            if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return;
            args.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked by Moth", "");
            if (_webPictures is not { } shown || PictureAddress(uri, shown.Version, shown.Addresses) is not { } address) return;
            using var deferral = args.GetDeferral();
            try
            {
                if (await shown.Loader.GetAsync(address) is not { } image) return;
                var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                await stream.WriteAsync(image.Data.AsBuffer());
                stream.Seek(0);
                args.Response = core.Environment.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {image.ContentType}");
            }
            catch (Exception ex)
            {
                // The view was closed meanwhile, or the picture couldn't be handed over: it stays blocked.
                System.Diagnostics.Debug.WriteLine($"Moth: couldn't show a picture: {ex.Message}");
            }
        };
    }

    /// <summary>
    /// Light shows the sender's own colors. Dark has the engine darken the page: backgrounds and text are switched
    /// together, so they stay readable, and pictures keep their colors.
    /// </summary>
    private static async Task SetWebViewThemeAsync(WebView2 webView, bool dark)
    {
        var core = webView.CoreWebView2;
        try
        {
            await core.CallDevToolsProtocolMethodAsync("Emulation.setAutoDarkModeOverride", dark ? "{\"enabled\":true}" : "{\"enabled\":false}");
        }
        catch (Exception ex)
        {
            // An engine without it: the message shows in its own light colors, which can always be read.
            System.Diagnostics.Debug.WriteLine($"Moth: couldn't darken the message: {ex.Message}");
            dark = false;
        }

        core.Profile.PreferredColorScheme = dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
    }

    /// <summary>Which picture a request to Moth's made-up site is for; null for any other request.</summary>
    private static string? PictureAddress(string uri, int version, IReadOnlyList<string> addresses)
    {
        var prefix = $"{RemoteImages.PlaceholderOrigin}/{version}/";
        return uri.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && int.TryParse(uri[prefix.Length..], out var i) &&
               i >= 0 && i < addresses.Count ? addresses[i] : null;
    }

    /// <summary>Closes the WebView2, which ends its Edge processes and gives their memory back.</summary>
    private void CloseWebView()
    {
        if (_webView is null) return;
        var webView = _webView;
        _webView = null;
        _webViewReady = null;
        _webPictures = null;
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
