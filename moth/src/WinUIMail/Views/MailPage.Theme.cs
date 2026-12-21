using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinUIMail.Core.Mail;
using WinUIMail.Services;

namespace WinUIMail.Views;

// Light or dark for the reading pane alone: it follows the rest of Moth unless the person switched the open message.
public sealed partial class MailPage
{
    /// <summary>What the reading pane shows now: light or dark, never Default.</summary>
    private ElementTheme PaneTheme => ViewModel.MessageTheme switch
    {
        MessageTheme.Light => ElementTheme.Light,
        MessageTheme.Dark => ElementTheme.Dark,
        _ => ActualTheme,
    };

    /// <summary>A theme color for something in the reading pane.</summary>
    private Brush PaneBrush(string key) => ThemeBrushes.Get(key, PaneTheme);

    /// <summary>Puts the open message's theme on the reading pane and redraws what was drawn in the old colors.</summary>
    private void ApplyPaneTheme()
    {
        var theme = PaneTheme;
        ReadingPane.RequestedTheme = ViewModel.MessageTheme == MessageTheme.App ? ElementTheme.Default : theme;
        // The pane is see-through, so in the other theme it needs a background of its own.
        ReadingPane.Background = theme == ActualTheme ? null : PaneBrush("SolidBackgroundFillColorBaseBrush");

        var dark = theme == ElementTheme.Dark;
        PaneThemeButton.Label = dark ? "Show in light" : "Show in dark";
        PaneThemeIcon.Glyph = dark ? "\uE706" : "\uE708"; // sun, moon
        ToolTipService.SetToolTip(PaneThemeButton, dark ? "Show this message in light colors" : "Show this message in dark colors");

        BuildExtras();
        _ = ShowHtmlAsync(ViewModel.BodyHtml);
    }

    private void SenderText_Loaded(object sender, RoutedEventArgs e) => ColorSenderLink();

    // Queued, so the text around the link has its new color by then.
    private void SenderText_ActualThemeChanged(FrameworkElement sender, object args) => DispatcherQueue.TryEnqueue(ColorSenderLink);

    /// <summary>Gives the sender's name the text color of the pane's theme; a link keeps the one it was made with.</summary>
    private void ColorSenderLink() => SenderLink.Foreground = SenderText.Foreground;

    /// <summary>Moth or Windows switched between light and dark.</summary>
    private void Page_ActualThemeChanged(FrameworkElement sender, object args) => ApplyPaneTheme();

    /// <summary>Theme resources changed. The pane may have a theme of its own, which the window's change doesn't reach.</summary>
    private void Settings_LookChanged(object? sender, EventArgs e)
    {
        AppSettings.LookUpColorsAgain(ReadingPane);
        ApplyPaneTheme();
    }

    private async void PaneTheme_Click(object sender, RoutedEventArgs e)
    {
        var chosen = PaneTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
        // Switching back to what the rest of Moth shows means following it again.
        await ViewModel.SetMessageThemeAsync(chosen == ActualTheme ? MessageTheme.App
            : chosen == ElementTheme.Light ? MessageTheme.Light : MessageTheme.Dark);
    }
}
