using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core.Appearance;
using WinUIMail.Services;

namespace WinUIMail.Views;

// Settings > Notifications and background.
public sealed partial class SettingsPage
{
    /// <summary>Shows the saved Notifications and background settings. Called once from the constructor.</summary>
    private void ShowNotificationSettings()
    {
        Bind(QuietFromCombo, AppSettings.QuietTimeChoices, TimeText, _settings.QuietFrom, v => _settings.QuietFrom = v);
        Bind(QuietUntilCombo, AppSettings.QuietTimeChoices, TimeText, _settings.QuietUntil, v => _settings.QuietUntil = v);
        ShowNotificationButtons();
        RunInBackgroundSwitch.IsOn = _settings.RunInBackground;
        Choose(SyncIntervalCombo, AppSettings.SyncIntervalChoices.ToList().IndexOf(_settings.SyncIntervalMinutes),
            i => _settings.SyncIntervalMinutes = AppSettings.SyncIntervalChoices[i]);
        Bind(MailDownloadCombo, AppSettings.MailDownloadChoices, n => $"Newest {n:N0}", _settings.MailDownloadCount, v => _settings.MailDownloadCount = v);
    }

    private bool _settingStartup;

    private void RunInBackgroundSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_settings.RunInBackground == RunInBackgroundSwitch.IsOn) return;
        _settings.RunInBackground = RunInBackgroundSwitch.IsOn;
        App.RunInBackgroundChanged(RunInBackgroundSwitch.IsOn);
    }

    private async Task ShowStartupStateAsync(StartupState? known = null)
    {
        var state = known ?? await WindowsShell.GetStartWithWindowsAsync();
        _settingStartup = true;
        StartupSwitch.IsOn = state == StartupState.On;
        _settingStartup = false;
        StartupSwitch.IsEnabled = state is StartupState.On or StartupState.Off;
        StartupCard.Description = state switch
        {
            StartupState.TurnedOffInWindows => "Turned off in Windows Settings > Apps > Startup. Turn it back on there.",
            StartupState.Blocked => "Your organization decides this on this PC.",
            _ => "Moth starts without a window, ready for new mail",
        };
    }

    private async void StartupSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_settingStartup) return;
        StartupSwitch.IsEnabled = false;
        var state = await WindowsShell.SetStartWithWindowsAsync(StartupSwitch.IsOn);
        await ShowStartupStateAsync(state);
        await ShowGlanceAsync();
    }

    private void ShowNotificationButtons()
    {
        FillButtonBoxes(MailButtonsPanel, NotificationButtons.Mail,
            () => _settings.MailNotificationButtons, ids => _settings.MailNotificationButtons = ids);
        FillButtonBoxes(ReminderButtonsPanel, NotificationButtons.Reminder,
            () => _settings.ReminderNotificationButtons, ids => _settings.ReminderNotificationButtons = ids);
    }

    private static void FillButtonBoxes(StackPanel panel, IReadOnlyList<NotificationButton> all,
        Func<IReadOnlyList<string>> get, Action<IReadOnlyList<string>> set)
    {
        var filling = false;
        for (var i = 0; i < NotificationButtons.Max; i++)
        {
            var slot = i;
            var box = new ComboBox { MinWidth = 120, ItemsSource = all.Select(b => b.Label).Prepend("None").ToList() };
            AutomationProperties.SetName(box, $"Button {slot + 1}");
            box.SelectionChanged += (_, _) =>
            {
                if (filling || box.SelectedIndex < 0) return;
                set(NotificationButtons.Choose(get(), slot, box.SelectedIndex == 0 ? null : all[box.SelectedIndex - 1].Id));
                Show();
            };
            panel.Children.Add(box);
        }
        Show();

        void Show()
        {
            filling = true;
            var ids = get();
            for (var i = 0; i < panel.Children.Count; i++)
                ((ComboBox)panel.Children[i]).SelectedIndex = i < ids.Count ? all.ToList().FindIndex(b => b.Id == ids[i]) + 1 : 0;
            filling = false;
        }
    }
}
