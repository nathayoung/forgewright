using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinUIMail.Core.Appearance;
using WinUIMail.Models;

namespace WinUIMail.Views;

// Settings > Appearance.
public sealed partial class SettingsPage
{
    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _settings.Theme = ThemeCombo.SelectedIndex switch
        {
            1 => ElementTheme.Light,
            2 => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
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

    private void BackdropCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (BackdropCombo.SelectedIndex >= 0) _settings.Backdrop = (WindowBackdrop)BackdropCombo.SelectedIndex;
    }

    private void ReadingPaneCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReadingPaneCombo.SelectedIndex >= 0)
        {
            _settings.ReadingPane = (ReadingPanePosition)ReadingPaneCombo.SelectedIndex;
        }
    }

    private void DensityCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DensityCombo.SelectedIndex >= 0)
        {
            _settings.ListDensity = (MessageListDensity)DensityCombo.SelectedIndex;
            EnableListCards();
        }
    }

    /// <summary>The compact list has no pictures or preview.</summary>
    private void EnableListCards() =>
        PreviewLinesCard.IsEnabled = _settings.ListDensity == MessageListDensity.Comfortable;
}
