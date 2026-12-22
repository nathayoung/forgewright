using Microsoft.UI.Xaml;
using WinUIMail.Services;

namespace WinUIMail.Views;

// Settings > People.
public sealed partial class SettingsPage
{
    /// <summary>Shows the saved People settings. Called once from the constructor.</summary>
    private void ShowPeopleSettings()
    {
        Choose(ContactSortCombo, _settings.ContactsByLastName ? 1 : 0, i => _settings.ContactsByLastName = i == 1);
        Bind(ContactSyncCombo, AppSettings.ContactSyncChoices, SyncEvery, _settings.ContactSyncMinutes, v => _settings.ContactSyncMinutes = v);
        Bind(ContactRecentCombo, AppSettings.ContactRecentMailChoices, n => n == 0 ? "None" : $"Newest {n}",
            _settings.ContactRecentMailCount, v => _settings.ContactRecentMailCount = v);
    }

    // The switch itself is bound to the setting; the jump list (right-click on the taskbar icon) lists People only when on.
    private void ContactsSwitch_Toggled(object sender, RoutedEventArgs e) =>
        _ = WindowsShell.SetUpJumpListAsync(_settings.PackageTracking, ContactsSwitch.IsOn, _settings.TasksEnabled);
}
