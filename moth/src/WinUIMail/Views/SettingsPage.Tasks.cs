using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core.Todo;
using WinUIMail.Services;

namespace WinUIMail.Views;

// Settings > Tasks.
public sealed partial class SettingsPage
{
    /// <summary>Shows the saved Tasks settings. Called once from the constructor.</summary>
    private void ShowTaskSettings()
    {
        TasksSwitch.IsOn = _settings.TasksEnabled;
        TasksOnlineSwitch.IsOn = _settings.TasksSyncOnline;
        FlaggedTasksSwitch.IsOn = _settings.FlaggedMailAsTasks;
        CompletedTasksSwitch.IsOn = _settings.ShowCompletedTasks;
        TaskSortCombo.SelectedIndex = (int)_settings.TaskSort;
        Bind(TaskSyncCombo, AppSettings.TaskSyncChoices,
            m => m == 0 ? "Only when I press Sync" : m % 60 == 0 ? (m == 60 ? "Every hour" : $"Every {m / 60} hours") : $"Every {m} minutes",
            _settings.TaskSyncMinutes, v => _settings.TaskSyncMinutes = v);
        EnableTaskCards();
    }

    private void EnableTaskCards()
    {
        var on = _settings.TasksEnabled;
        TasksOnlineCard.IsEnabled = FlaggedTasksCard.IsEnabled = CompletedTasksCard.IsEnabled = TaskSortCard.IsEnabled = on;
        TaskSyncCard.IsEnabled = on && _settings.TasksSyncOnline;
    }

    private void TasksSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        _settings.TasksEnabled = TasksSwitch.IsOn;
        EnableTaskCards();
        _ = WindowsShell.SetUpJumpListAsync(_settings.PackageTracking, _settings.ContactsEnabled, _settings.TasksEnabled);
        _ = ShowGlanceAsync();
    }

    private void TasksOnlineSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        _settings.TasksSyncOnline = TasksOnlineSwitch.IsOn;
        EnableTaskCards();
        _ = ShowGlanceAsync();
    }

    private void FlaggedTasksSwitch_Toggled(object sender, RoutedEventArgs e) =>
        _settings.FlaggedMailAsTasks = FlaggedTasksSwitch.IsOn;

    private void CompletedTasksSwitch_Toggled(object sender, RoutedEventArgs e) =>
        _settings.ShowCompletedTasks = CompletedTasksSwitch.IsOn;

    private void TaskSortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TaskSortCombo.SelectedIndex >= 0) _settings.TaskSort = (TodoSort)TaskSortCombo.SelectedIndex;
    }
}
