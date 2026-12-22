using Microsoft.UI.Xaml;
using WinUIMail.Core.Todo;
using WinUIMail.Services;

namespace WinUIMail.Views;

// Settings > Tasks.
public sealed partial class SettingsPage
{
    /// <summary>Shows the saved Tasks settings. Called once from the constructor.</summary>
    private void ShowTaskSettings()
    {
        Choose(TaskSortCombo, (int)_settings.TaskSort, i => _settings.TaskSort = (TodoSort)i);
        Bind(TaskSyncCombo, AppSettings.TaskSyncChoices, SyncEvery, _settings.TaskSyncMinutes, v => _settings.TaskSyncMinutes = v);
    }

    // The switch itself is bound to the setting; the jump list (right-click on the taskbar icon) lists Tasks only when on.
    private void TasksSwitch_Toggled(object sender, RoutedEventArgs e) =>
        _ = WindowsShell.SetUpJumpListAsync(_settings.PackageTracking, _settings.ContactsEnabled, TasksSwitch.IsOn);
}
