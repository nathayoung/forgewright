using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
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

    private void SyncErrorBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        ViewModel.ErrorMessage = null;
    }

    /// <summary>Opens the calendar. Picking a folder in the pane goes back to mail.</summary>
    private void Calendar_Click(object sender, RoutedEventArgs e)
    {
        // Clear the folder selection first, so clicking the same folder again counts as a choice.
        ContentFrame.Navigate(typeof(CalendarPage), null, new EntranceNavigationTransitionInfo());
        NavView.SelectedItem = null;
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
}
