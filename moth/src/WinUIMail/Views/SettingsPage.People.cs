using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Services;

namespace WinUIMail.Views;

// Settings > People.
public sealed partial class SettingsPage
{
    /// <summary>Shows the saved People settings. Called once from the constructor.</summary>
    private void ShowPeopleSettings()
    {
        ContactsSwitch.IsOn = _settings.ContactsEnabled;
        ContactsOnlineSwitch.IsOn = _settings.ContactsSyncOnline;
        ContactsSuggestSwitch.IsOn = _settings.ContactsInSuggestions;
        ContactsFrequentSwitch.IsOn = _settings.ContactsFrequent;
        ContactBirthdaysSwitch.IsOn = _settings.ContactBirthdays;
        ContactSortCombo.SelectedIndex = _settings.ContactsByLastName ? 1 : 0;
        Bind(ContactSyncCombo, AppSettings.ContactSyncChoices,
            m => m == 0 ? "Only when I press Sync" : m % 60 == 0 ? (m == 60 ? "Every hour" : $"Every {m / 60} hours") : $"Every {m} minutes",
            _settings.ContactSyncMinutes, v => _settings.ContactSyncMinutes = v);
        Bind(ContactRecentCombo, AppSettings.ContactRecentMailChoices, n => n == 0 ? "None" : $"Newest {n}",
            _settings.ContactRecentMailCount, v => _settings.ContactRecentMailCount = v);
        EnablePeopleCards();
    }

    private void EnablePeopleCards()
    {
        var on = _settings.ContactsEnabled;
        ContactsOnlineCard.IsEnabled = ContactsSuggestCard.IsEnabled = ContactSortCard.IsEnabled = ContactRecentCard.IsEnabled = on;
        ContactsFrequentCard.IsEnabled = ContactBirthdaysCard.IsEnabled = on;
        ContactSyncCard.IsEnabled = on && _settings.ContactsSyncOnline;
    }

    private void ContactsSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        _settings.ContactsEnabled = ContactsSwitch.IsOn;
        EnablePeopleCards();
        _ = WindowsShell.SetUpJumpListAsync(_settings.PackageTracking, _settings.ContactsEnabled, _settings.TasksEnabled);
        _ = ShowGlanceAsync();
    }

    private void ContactsOnlineSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        _settings.ContactsSyncOnline = ContactsOnlineSwitch.IsOn;
        EnablePeopleCards();
        _ = ShowGlanceAsync();
    }

    private void ContactsSuggestSwitch_Toggled(object sender, RoutedEventArgs e) =>
        _settings.ContactsInSuggestions = ContactsSuggestSwitch.IsOn;

    private void ContactsFrequentSwitch_Toggled(object sender, RoutedEventArgs e) =>
        _settings.ContactsFrequent = ContactsFrequentSwitch.IsOn;

    private void ContactBirthdaysSwitch_Toggled(object sender, RoutedEventArgs e) =>
        _settings.ContactBirthdays = ContactBirthdaysSwitch.IsOn;

    private void ContactSortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ContactSortCombo.SelectedIndex >= 0) _settings.ContactsByLastName = ContactSortCombo.SelectedIndex == 1;
    }
}
