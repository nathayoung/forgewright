using WinUIMail.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using WinUIMail.Core.Appearance;
using WinUIMail.Models;

namespace WinUIMail.Views;

// Settings > Appearance.
public sealed partial class SettingsPage
{
    /// <summary>Shows the saved Appearance settings. Called once from the constructor.</summary>
    private void ShowAppearanceSettings()
    {
        Choose(ThemeCombo, _settings.Theme switch { ElementTheme.Light => 1, ElementTheme.Dark => 2, _ => 0 },
            i => _settings.Theme = i switch { 1 => ElementTheme.Light, 2 => ElementTheme.Dark, _ => ElementTheme.Default });
        ShowAccent();
        Choose(BackdropCombo, (int)_settings.Backdrop, i => _settings.Backdrop = (WindowBackdrop)i);
        Choose(ReadingPaneCombo, (int)_settings.ReadingPane, i => _settings.ReadingPane = (ReadingPanePosition)i);
        Choose(DensityCombo, (int)_settings.ListDensity, i => _settings.ListDensity = (MessageListDensity)i);
        Bind(PreviewLinesCombo, AppSettings.PreviewLineChoices, n => n switch { 0 => "None", 1 => "1 line", _ => $"{n} lines" },
            _settings.PreviewLines, v => _settings.PreviewLines = v);
        Bind(SenderPicturesCombo, [0, 1, 2], n => (SenderPictures)n switch
        {
            SenderPictures.Colored => "A color for each person",
            SenderPictures.Plain => "Gray",
            _ => "None",
        }, (int)_settings.SenderPictures, v => _settings.SenderPictures = (SenderPictures)v);
        Bind(StartPageCombo, [0, 1, 2, 3, 4], n => ((StartPage)n).ToString(), (int)_settings.StartPage, v => _settings.StartPage = (StartPage)v);
    }

    private void ShowAccent()
    {
        AccentDot.Fill = AccountBrushes.For(_settings.AccentColors.Base);
        AccentName.Text = _settings.Accent is { } hex ? AccountColors.FromHex(hex).Name : "Same as Windows";
        AutomationProperties.SetName(AccentButton, $"Accent color: {AccentName.Text}");
    }

    private void AccentButton_Click(object sender, RoutedEventArgs e) =>
        ColorChoiceFlyout.Show(AccentButton, _settings.Accent, ((SolidColorBrush)AccentDot.Fill).Color, hex =>
        {
            _settings.Accent = hex;
            ShowAccent();
        }, resetText: "Same as Windows");
}
