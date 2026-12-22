using Microsoft.UI.Xaml.Media.Animation;
using Moth.Views;

namespace Moth;

// How Moth opens: the start page, and starts from a notification, Share, the jump list or a link to a message.
public sealed partial class MainWindow
{
    /// <summary>Moth was opened for something, such as Calendar in the taskbar menu: that wins over the start page.</summary>
    private bool _openedForSomething;

    /// <summary>The page chosen in Settings > Appearance. Mail is there already.</summary>
    private void OpenStartPage()
    {
        if (_openedForSomething || !ViewModel.HasAccounts || ContentFrame.CurrentSourcePageType != typeof(MailPage)) return;
        switch (_settings.StartPage)
        {
            case Services.StartPage.Calendar: ShowCalendar(null); break;
            case Services.StartPage.People when ViewModel.People.IsEnabled: ShowPeople(); break;
            case Services.StartPage.Tasks when ViewModel.Tasks.IsEnabled: ShowTasks(); break;
            case Services.StartPage.Packages when ViewModel.Packages.IsEnabled: ShowPackages(); break;
        }
    }

    /// <summary>The taskbar menu (jump list) and the tray menu: New mail, Calendar, Packages.</summary>
    public async Task HandleLaunchArgumentsAsync(string arguments)
    {
        _openedForSomething |= !_accountsLoaded && arguments.Trim().Length > 0;
        switch (arguments.Trim())
        {
            case Services.WindowsShell.NewMailArgument:
                if (ViewModel.LoadCommand.ExecutionTask is { } loading) await loading;
                NewMail();
                break;
            case Services.WindowsShell.CalendarArgument:
                ShowCalendar(null);
                break;
            case Services.WindowsShell.PackagesArgument:
                ShowPackages();
                break;
            case Services.WindowsShell.PeopleArgument:
                ShowPeople();
                break;
            case Services.WindowsShell.TasksArgument:
                ShowTasks();
                break;
        }
    }

    /// <summary>Files, text or links shared to Moth from another app: each share opens a new email.</summary>
    public async Task OpenSharesAsync()
    {
        if (ViewModel.LoadCommand.ExecutionTask is { } loading) await loading;
        if (!ViewModel.HasAccounts)
        {
            await ShowMessageAsync("Add an account first", "To share to Moth, add a mail account in Settings first.");
            return;
        }

        var folder = ViewModel.SelectedFolder;
        var accountId = folder is { IsAllInboxes: false, IsVirtual: false } ? folder.AccountId : ViewModel.Accounts[0].Id;
        foreach (var start in await Services.SharedItems.TakeAllAsync(accountId)) Views.ComposeWindow.Open(start);
    }

    /// <summary>A notification was clicked: show its message.</summary>
    public async Task OpenMessageAsync(long messageId)
    {
        _openedForSomething = true;
        if (ViewModel.LoadCommand.ExecutionTask is { } loading) await loading;
        if (ContentFrame.CurrentSourcePageType != typeof(MailPage))
            ContentFrame.Navigate(typeof(MailPage), null, new EntranceNavigationTransitionInfo());
        if (await ViewModel.OpenMessageAsync(messageId))
        {
            NavView.SelectedItem = ViewModel.SelectedFolder;
            return;
        }

        await ShowMessageAsync("Message not found", "That message is no longer here. It may have been deleted or moved, by you or a rule.");
    }
}
