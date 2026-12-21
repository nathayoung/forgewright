using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core;
using WinUIMail.Core.Appearance;
using WinUIMail.Services;

namespace WinUIMail.Views;

// Settings > At a glance: the values that decide what Moth does on its own, in one short list.
public sealed partial class SettingsPage
{
    private List<(string Label, string Value)> _glance = [];

    /// <summary>Rebuilds the list from the current settings. Runs when the page opens and after a change below.</summary>
    private async Task ShowGlanceAsync()
    {
        static string Every(int minutes, string manual) =>
            minutes == 0 ? manual : minutes == 1 ? "Every minute" : minutes == 60 ? "Every hour" : $"Every {minutes} minutes";

        var rules = 0;
        try
        {
            rules = (await App.Services.GetRequiredService<MailService>().GetRulesAsync()).Count(r => r.Enabled);
        }
        catch (Exception)
        {
            // Rules can't be read right now: show none.
        }
        var startup = await WindowsShell.GetStartWithWindowsAsync();

        _glance =
        [
            ("New Inbox mail", _settings.LiveInbox ? "Arrives right away (live connection)" : "Found when all folders are checked"),
            ("All folders checked", Every(_settings.SyncIntervalMinutes, "Only when you press Sync")),
            ("Calendars checked", Every(_settings.CalendarSyncMinutes, "Only when you press Refresh")),
            ("Notifications", !_settings.NewMailAlerts ? "Off" : _settings.QuietHoursOn ? "New Inbox mail, with quiet hours" : "New Inbox mail"),
            ("Closing the window", _settings.RunInBackground ? "Moth keeps running by the clock" : "Quits Moth"),
            ("Start with Windows", startup == StartupState.On ? "On" : "Off"),
            ("Formatted email", _settings.MessageRenderer == MessageRenderer.WebView
                ? $"Edge engine (WebView2), messages up to {WebViewSize(_settings.WebViewMaxKb)}"
                : "Drawn by Moth (native)"),
            ("Downloaded per folder", $"Newest {_settings.MailDownloadCount:N0} messages"),
            ("Rules on", rules == 0 ? "None" : rules.ToString()),
            ("Package tracking", _settings.PackageTracking ? $"On, mail from the last {_settings.PackageLookBackDays} days" : "Off"),
            ("Contacts checked", !_settings.ContactsEnabled ? "Off (People page hidden)"
                : !_settings.ContactsSyncOnline ? "Not synced (only On this PC)"
                : Every(_settings.ContactSyncMinutes, "Only when you press Sync")),
            ("Tasks checked", !_settings.TasksEnabled ? "Off (Tasks page hidden)"
                : !_settings.TasksSyncOnline ? "Not synced (only On this PC)"
                : Every(_settings.TaskSyncMinutes, "Only when you press Sync")),
        ];

        GlanceGrid.Children.Clear();
        GlanceGrid.RowDefinitions.Clear();
        var secondary = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        for (var i = 0; i < _glance.Count; i++)
        {
            GlanceGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = _glance[i].Label, Foreground = secondary };
            var value = new TextBlock { Text = _glance[i].Value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            Grid.SetRow(label, i);
            Grid.SetRow(value, i);
            Grid.SetColumn(value, 1);
            GlanceGrid.Children.Add(label);
            GlanceGrid.Children.Add(value);
        }
    }

    private void CopyGlance_Click(object sender, RoutedEventArgs e)
    {
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(string.Join(Environment.NewLine, _glance.Select(g => $"{g.Label}: {g.Value}")));
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
    }
}
