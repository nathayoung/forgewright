using Microsoft.UI.Xaml;

namespace WinUIMail.Views;

// Settings > Calendar (its drop-downs are filled in SettingsPage.Controls.cs).
public sealed partial class SettingsPage
{
    private void MatchCalendarColorsSwitch_Toggled(object sender, RoutedEventArgs e) =>
        _settings.MatchCalendarColors = MatchCalendarColorsSwitch.IsOn;
}
