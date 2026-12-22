using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Moth.Models;
using Moth.ViewModels;
using Moth.Views;

namespace Moth;

// Moving between Mail, Calendar, People, Tasks, Packages and Settings, and keeping the menu in step.
public sealed partial class MainWindow
{
    private void NewMail_Click(object sender, RoutedEventArgs e) => NewMail();

    /// <summary>A new mail window (Ctrl+N), sent from the account whose folder is open (or the first account).</summary>
    private void NewMail()
    {
        if (!ViewModel.HasAccounts) return;
        var folder = ViewModel.SelectedFolder;
        var accountId = folder is { IsAllInboxes: false, IsVirtual: false } ? folder.AccountId : ViewModel.Accounts[0].Id;
        Views.ComposeWindow.Open(Core.Sending.ComposeStart.New(accountId));
    }

    /// <summary>Back to mail (Ctrl+1): the folder that was open last.</summary>
    private void ShowMail()
    {
        if (!ViewModel.HasAccounts) return;
        NavView.SelectedItem = ViewModel.SelectedFolder;
        if (ContentFrame.CurrentSourcePageType != typeof(MailPage))
        {
            ContentFrame.Navigate(typeof(MailPage), null, new EntranceNavigationTransitionInfo());
        }
    }

    private bool IsOnSettings => ContentFrame.CurrentSourcePageType == typeof(SettingsPage);

    private bool IsOnCalendar => ContentFrame.CurrentSourcePageType == typeof(CalendarPage);

    private bool IsOnPackages => ContentFrame.CurrentSourcePageType == typeof(PackagesPage);

    private bool IsOnPeople => ContentFrame.CurrentSourcePageType == typeof(PeoplePage);

    private bool IsOnTasks => ContentFrame.CurrentSourcePageType == typeof(TasksPage);

    /// <summary>Marks the open page in the menu. Folders and Settings are marked by NavigationView itself.</summary>
    private void ShowOpenPage(object sender, NavigationEventArgs e)
    {
        ShowSearchKind();
        Mark(CalendarMark, CalendarButton, IsOnCalendar);
        Mark(PeopleMark, PeopleButton, IsOnPeople);
        Mark(TasksMark, TasksButton, IsOnTasks);
        Mark(PackagesMark, PackagesButton, IsOnPackages);

        static void Mark(Border mark, Button button, bool open)
        {
            mark.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(button, open ? "Open" : "");
        }
    }

    /// <summary>Keeps the pane selection and the page in the frame in step with the view model.</summary>
    private void SyncNavigationWithViewModel()
    {
        // Settings, the calendar and packages stay put while mail syncs in the background.
        if (IsOnSettings || IsOnCalendar || IsOnPackages || IsOnPeople || IsOnTasks) return;

        if (!ViewModel.HasAccounts)
        {
            if (!_accountsLoaded) return; // still starting: don't flash the welcome page
            NavView.SelectedItem = null;
            if (ContentFrame.CurrentSourcePageType != typeof(WelcomePage))
            {
                ContentFrame.Navigate(typeof(WelcomePage), null, new EntranceNavigationTransitionInfo());
            }

            return;
        }

        if (!ReferenceEquals(NavView.SelectedItem, ViewModel.SelectedFolder))
        {
            NavView.SelectedItem = ViewModel.SelectedFolder;
        }

        if (ContentFrame.CurrentSourcePageType != typeof(MailPage))
        {
            ContentFrame.Navigate(typeof(MailPage), null, new EntranceNavigationTransitionInfo());
        }
    }

    private void AppTitleBar_PaneToggleRequested(TitleBar sender, object args)
    {
        NavView.IsPaneOpen = !NavView.IsPaneOpen;
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected)
        {
            ContentFrame.Navigate(typeof(SettingsPage), null, args.RecommendedNavigationTransitionInfo);
            return;
        }

        if (args.SelectedItem is FolderItem folder)
        {
            ViewModel.SelectedFolder = folder;
            if (ContentFrame.CurrentSourcePageType != typeof(MailPage))
            {
                ContentFrame.Navigate(typeof(MailPage), null, new EntranceNavigationTransitionInfo());
            }
        }
    }

    /// <summary>Opens the calendar. Picking a folder in the pane goes back to mail.</summary>
    private void Calendar_Click(object sender, RoutedEventArgs e) => ShowCalendar(null);

    /// <summary>Brings Moth to the front on the calendar, on <paramref name="day"/> if given (from a reminder click).</summary>
    public async void ShowCalendar(DateOnly? day)
    {
        try
        {
            if (!IsOnCalendar)
            {
                ContentFrame.Navigate(typeof(CalendarPage), null, new EntranceNavigationTransitionInfo());
            }
            // Clear the folder selection, so clicking the same folder again counts as a choice.
            NavView.SelectedItem = null;
            if (NavView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftMinimal) NavView.IsPaneOpen = false;
            Activate();
            if (day is { } d)
            {
                await App.Services.GetRequiredService<CalendarViewModel>().SelectDayAsync(d);
            }
        }
        catch (Exception ex)
        {
            ShowError(Services.CrashReporter.Report(ex, "Opening calendar"));
        }
    }

    private void Packages_Click(object sender, RoutedEventArgs e) => ShowPackages();

    /// <summary>Brings Moth to the front on the Packages page (also from a package notification).</summary>
    public void ShowPackages()
    {
        try
        {
            if (!IsOnPackages)
            {
                ContentFrame.Navigate(typeof(PackagesPage), null, new EntranceNavigationTransitionInfo());
            }
            NavView.SelectedItem = null;
            if (NavView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftMinimal) NavView.IsPaneOpen = false;
            Activate();
        }
        catch (Exception ex)
        {
            ShowError(Services.CrashReporter.Report(ex, "Opening packages"));
        }
    }

    /// <summary>"Open email" on a package: back to mail, on that email.</summary>
    public Task OpenMessageFromPackagesAsync(long messageId) => OpenMessageFromPageAsync(messageId, ShowPackages);

    /// <summary>
    /// Back to mail, on that email (from the Packages or People page). If it's gone, <paramref name="goBack"/>
    /// returns to the page and a message says so.
    /// </summary>
    public async Task OpenMessageFromPageAsync(long messageId, Action goBack)
    {
        ContentFrame.Navigate(typeof(MailPage), null, new EntranceNavigationTransitionInfo());
        if (await ViewModel.OpenMessageAsync(messageId))
        {
            NavView.SelectedItem = ViewModel.SelectedFolder;
            return;
        }

        goBack();
        await ShowMessageAsync("Email not found", "That email is no longer in Moth. It may have been deleted or moved.");
    }

    private void People_Click(object sender, RoutedEventArgs e) => ShowPeople();

    /// <summary>Brings Moth to the front on the People page.</summary>
    public void ShowPeople()
    {
        try
        {
            if (!IsOnPeople)
            {
                ContentFrame.Navigate(typeof(PeoplePage), null, new EntranceNavigationTransitionInfo());
            }
            NavView.SelectedItem = null;
            if (NavView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftMinimal) NavView.IsPaneOpen = false;
            Activate();
        }
        catch (Exception ex)
        {
            ShowError(Services.CrashReporter.Report(ex, "Opening people"));
        }
    }

    /// <summary>Opens the People page on whoever has this address, saved or not (from a message).</summary>
    public async Task ShowPersonAsync(Core.Model.EmailAddress address)
    {
        ShowPeople();
        await ViewModel.People.ShowAddressAsync(address);
    }

    private void Tasks_Click(object sender, RoutedEventArgs e) => ShowTasks();

    /// <summary>Brings Moth to the front on the Tasks page.</summary>
    public void ShowTasks()
    {
        try
        {
            if (!IsOnTasks)
            {
                ContentFrame.Navigate(typeof(TasksPage), null, new EntranceNavigationTransitionInfo());
            }
            NavView.SelectedItem = null;
            if (NavView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftMinimal) NavView.IsPaneOpen = false;
            Activate();
        }
        catch (Exception ex)
        {
            ShowError(Services.CrashReporter.Report(ex, "Opening tasks"));
        }
    }

    /// <summary>Brings Moth to the front on Settings (from a "Change templates…" menu item, for one).</summary>
    public void ShowSettings(string section)
    {
        if (ContentFrame.Content is SettingsPage page) page.ShowSection(section);
        else SettingsPage.OpenAt = section;
        NavView.SelectedItem = NavView.SettingsItem;
        Activate();
    }

    /// <summary>Opens Settings at the list of buttons above a message.</summary>
    public void OpenReadingButtonSettings()
    {
        SettingsPage.OpenAt = SettingsPage.ReadingName;
        SettingsPage.OpenAtReadingButtons = true;
        NavView.SelectedItem = NavView.SettingsItem;
    }
}
