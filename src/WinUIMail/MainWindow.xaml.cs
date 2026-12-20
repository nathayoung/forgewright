using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.ApplicationModel.DataTransfer;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Model;
using WinUIMail.Models;
using WinUIMail.ViewModels;
using WinUIMail.Views;

namespace WinUIMail;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        ViewModel = App.Services.GetRequiredService<ShellViewModel>();
        InitializeComponent();

        // Draw our own title bar over the Mica backdrop.
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 800));

        // The theme picked in Settings (light, dark, or follow Windows).
        App.Services.GetRequiredService<Services.AppSettings>().ApplyTheme(this);

        ViewModel.NavItemsRebuilt += (_, _) => SyncNavigationWithViewModel();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.SelectedFolder)) SyncNavigationWithViewModel();
        };
    }

    public ShellViewModel ViewModel { get; }

    private bool IsOnSettings => ContentFrame.CurrentSourcePageType == typeof(SettingsPage);

    private bool IsOnCalendar => ContentFrame.CurrentSourcePageType == typeof(CalendarPage);

    private async void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.LoadCommand.ExecuteAsync(null);
            SyncNavigationWithViewModel();
        }
        catch (Exception ex)
        {
            ShowError(Services.CrashReporter.Report(ex, "Loading accounts"));
        }
    }

    /// <summary>Shows an unexpected error in a dialog with its full text, so it can be copied and reported.</summary>
    public async void ShowError(string details)
    {
        if (Content?.XamlRoot is null || _showingError) return;
        _showingError = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = "Something went wrong",
                CloseButtonText = "Close",
                Content = new ScrollViewer
                {
                    MaxHeight = 400,
                    Content = new TextBlock
                    {
                        Text = $"This is saved in {Services.CrashReporter.LogPath}{Environment.NewLine}{Environment.NewLine}{details}",
                        IsTextSelectionEnabled = true,
                        TextWrapping = TextWrapping.Wrap,
                    },
                },
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"WinUIMail: couldn't show error dialog: {ex}");
        }
        finally
        {
            _showingError = false;
        }
    }

    private bool _showingError;

    /// <summary>Opens the add-account dialog; on success shows the new account's Inbox.</summary>
    public async Task ShowAddAccountDialogAsync()
    {
        var dialog = new AddAccountDialog { XamlRoot = Content.XamlRoot };
        await dialog.ShowAsync();
        if (dialog.ViewModel.AddedAccount is { } account)
        {
            // Show the mail page straight away; folders and messages fill in as the first sync runs.
            ContentFrame.Navigate(typeof(MailPage), null, new EntranceNavigationTransitionInfo());
            await ViewModel.OnAccountAddedAsync(account);
            SyncNavigationWithViewModel();
        }
    }

    /// <summary>Keeps the pane selection and the page in the frame in step with the view model.</summary>
    private void SyncNavigationWithViewModel()
    {
        // Settings and the calendar stay put while mail syncs in the background.
        if (IsOnSettings || IsOnCalendar) return;

        if (!ViewModel.HasAccounts)
        {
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

    /// <summary>Enter or the search icon: search now, and show the results if Settings is open.</summary>
    private async void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (!ViewModel.HasAccounts) return;
        if (ContentFrame.CurrentSourcePageType != typeof(MailPage))
        {
            NavView.SelectedItem = ViewModel.SelectedFolder;
            ContentFrame.Navigate(typeof(MailPage), null, new EntranceNavigationTransitionInfo());
        }

        await ViewModel.SearchNowAsync(args.QueryText);
    }

    private void SyncErrorBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        ViewModel.ErrorMessage = null;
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

    private async void AddAccount_Click(object sender, RoutedEventArgs e)
    {
        await ShowAddAccountDialogAsync();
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

    // ------------------------------------------------------------ moving folders

    /// <summary>The folder being dragged in the folder pane, if any.</summary>
    private FolderItem? _draggedFolder;

    private void Folder_DragStarting(UIElement sender, DragStartingEventArgs args)
    {
        _draggedFolder = (sender as FrameworkElement)?.Tag as FolderItem;
        if (_draggedFolder is null)
        {
            args.Cancel = true;
            return;
        }

        args.Data.SetText(_draggedFolder.Name);
        args.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private void Folder_DragOver(object sender, DragEventArgs e)
    {
        var target = (sender as FrameworkElement)?.Tag as FolderItem;
        AcceptIf(e, _draggedFolder is { } dragged && target is not null && ViewModel.CanMoveFolder(dragged, target),
            target is null ? null : $"Move into {target.Name}");
    }

    private async void Folder_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_draggedFolder is { } dragged && (sender as FrameworkElement)?.Tag is FolderItem target)
        {
            _draggedFolder = null;
            await MoveFolderAsync(dragged, target);
        }
    }

    private void AccountHeader_DragOver(object sender, DragEventArgs e)
    {
        var header = (sender as FrameworkElement)?.Tag as AccountHeaderItem;
        AcceptIf(e, _draggedFolder is { } dragged && header is not null && dragged.AccountId == header.AccountId &&
            ViewModel.CanMoveFolder(dragged, null), "Move to the top level");
    }

    private async void AccountHeader_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_draggedFolder is { } dragged && (sender as FrameworkElement)?.Tag is AccountHeaderItem header &&
            dragged.AccountId == header.AccountId)
        {
            _draggedFolder = null;
            await MoveFolderAsync(dragged, null);
        }
    }

    private static void AcceptIf(DragEventArgs e, bool ok, string? caption)
    {
        e.AcceptedOperation = ok ? DataPackageOperation.Move : DataPackageOperation.None;
        if (ok && caption is not null) e.DragUIOverride.Caption = caption;
        e.Handled = true;
    }

    /// <summary>Right-click "Move folder to...": asks where, then moves it.</summary>
    private async void MoveFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FolderItem folder) return;
        var targets = ViewModel.MoveTargets(folder);
        var account = ViewModel.Accounts.FirstOrDefault(a => a.Id == folder.AccountId);
        if (targets.Count == 0)
        {
            await ShowMessageAsync("Move folder", $"There's nowhere else to move \"{folder.Name}\".");
            return;
        }

        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            MaxHeight = 360,
            ItemsSource = targets.Select(t => t is null
                ? $"Top level of {account?.EmailAddress ?? "this account"}"
                : FolderPath(t)).ToList(),
        };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = $"Move \"{folder.Name}\" to",
            Content = list,
            PrimaryButtonText = "Move",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = list.SelectedIndex >= 0;
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && list.SelectedIndex >= 0)
        {
            await MoveFolderAsync(folder, targets[list.SelectedIndex]);
        }
    }

    /// <summary>A folder's place in its account, such as "Archive › School".</summary>
    private static string FolderPath(FolderItem folder)
    {
        if (folder.Role == FolderRole.Inbox || folder.Folder.Delimiter is not { } d) return folder.Name;
        return string.Join(" \u203A ", folder.Folder.FullName.Split(d));
    }

    private async Task MoveFolderAsync(FolderItem folder, FolderItem? newParent)
    {
        try
        {
            await ViewModel.MoveFolderAsync(folder, newParent);
        }
        catch (Exception ex)
        {
            var account = ViewModel.Accounts.FirstOrDefault(a => a.Id == folder.AccountId);
            var reason = account is null ? ex.Message : MailErrorMessages.Describe(ex, account);
            await ShowMessageAsync("Couldn't move the folder", reason);
        }
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        if (Content?.XamlRoot is null) return;
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "OK",
        };
        await dialog.ShowAsync();
    }
}
