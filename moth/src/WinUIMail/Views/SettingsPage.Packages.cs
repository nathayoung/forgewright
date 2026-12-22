using Microsoft.UI.Xaml;

namespace WinUIMail.Views;

// Settings > Packages.
public sealed partial class SettingsPage
{
    private void PackageTrackingSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        _settings.PackageTracking = PackageTrackingSwitch.IsOn;
        PackageAutoFindCard.IsEnabled = PackageNotificationsCard.IsEnabled = PackageTrackingSwitch.IsOn;
        PackageLookBackCard.IsEnabled = PackageStaleCard.IsEnabled = PackageTrackingSwitch.IsOn;
        _ = ShowGlanceAsync();
    }

    private void PackageAutoFindSwitch_Toggled(object sender, RoutedEventArgs e) =>
        _settings.PackageAutoFind = PackageAutoFindSwitch.IsOn;

    private void PackageNotificationsSwitch_Toggled(object sender, RoutedEventArgs e) =>
        _settings.PackageNotifications = PackageNotificationsSwitch.IsOn;
}
