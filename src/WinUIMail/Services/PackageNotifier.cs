using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using WinUIMail.Models;

namespace WinUIMail.Services;

/// <summary>Windows notifications for package news. Clicking one opens the Packages page (see ReminderNotifier).</summary>
public static class PackageNotifier
{
    /// <summary>The notification argument that marks a package notification.</summary>
    public const string Argument = "packages";

    public static void Show(PackageItem item)
    {
        try
        {
            if (!AppNotificationManager.IsSupported()) return;
            var builder = new AppNotificationBuilder()
                .AddArgument(Argument, item.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .AddText($"{item.Title}: {item.StatusText}")
                .AddText(item.CarrierAndNumber);
            AppNotificationManager.Default.Show(builder.BuildNotification());
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Package notification");
        }
    }
}
