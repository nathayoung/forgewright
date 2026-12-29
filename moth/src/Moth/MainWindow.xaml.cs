using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Moth.Core.Accounts;
using Moth.ViewModels;
using Moth.Views;

namespace Moth;

/// <summary>Moth's main window. Each feature has its own MainWindow.&lt;Feature&gt;.cs.</summary>
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        ViewModel = App.Services.GetRequiredService<ShellViewModel>();
        _settings = App.Services.GetRequiredService<Services.AppSettings>();
        Outbox = App.Services.GetRequiredService<OutboxViewModel>();
        InitializeComponent();
        ContentFrame.Navigated += ShowOpenPage;

        // The window shows before the local databases are ready; its pages can't be opened until then.
        NavView.IsHitTestVisible = false;

        // Draw our own title bar over the Mica backdrop.
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        RestoreWindowSize();
        Closed += (_, _) => SaveWindowSize();
        NavView.IsPaneOpen = _settings.FolderPaneOpen;
        AddShortcuts();

        // The Outbox: Undo for just-sent mail, and what waits for later or for a connection.
        Outbox.Reopen += (_, start) => Views.ComposeWindow.Open(start);
        Outbox.Problem += (_, problem) =>
        {
            SendNoteBar.Message = problem;
            SendNoteBar.IsOpen = true;
        };
        AppWindow.Closing += AppWindow_Closing;

        // The theme and window background picked in Settings.
        _settings.Follow(this);

        ViewModel.NavItemsRebuilt += (_, _) => SyncNavigationWithViewModel();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.SelectedFolder)) SyncNavigationWithViewModel();
        };
    }

    public ShellViewModel ViewModel { get; }

    public OutboxViewModel Outbox { get; }

    private bool _outboxFlushed;

    private readonly Services.AppSettings _settings;

    /// <summary>
    /// Closing the window: Moth keeps running in the background (Settings > Notifications), with its icon by the clock,
    /// unless that is turned off or Quit was chosen. When it really closes, mail still in its undo seconds goes out
    /// first, instead of waiting for the next start. (Send later mail stays in the Outbox and goes when its time has
    /// come and Moth runs.)
    /// </summary>
    private async void AppWindow_Closing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        if (!App.IsQuitting && _settings.RunInBackground)
        {
            args.Cancel = true;
            SaveWindowSize();
            AppWindow.Hide();
            if (!_settings.BackgroundNoticeShown)
            {
                _settings.BackgroundNoticeShown = true;
                Services.MailNotifier.ShowStillRunning();
            }

            return;
        }

        var undoWindow = TimeSpan.FromSeconds(_settings.UndoSendSeconds + 5);
        // Task and calendar changes show before Microsoft or Google has them, so they get a moment to arrive.
        var saving = Task.WhenAll(App.Services.GetRequiredService<TasksViewModel>().WhenSavedAsync(),
            App.Services.GetRequiredService<CalendarViewModel>().WhenSavedAsync());
        if (_outboxFlushed || (!Outbox.HasDueWithin(undoWindow) && saving.IsCompleted))
        {
            if (App.IsQuitting) DispatcherQueue.TryEnqueue(() => Application.Current.Exit());
            return;
        }

        args.Cancel = true;
        _outboxFlushed = true;
        AppWindow.Hide();
        await Outbox.FlushAsync(undoWindow);
        await Task.WhenAny(saving, Task.Delay(TimeSpan.FromSeconds(10)));
        Close();
        if (App.IsQuitting) Application.Current.Exit();
    }

    private bool _loadStarted;

    /// <summary>The accounts have been read, so having none means there are none.</summary>
    private bool _accountsLoaded;

    /// <summary>Loads accounts and starts checking mail, once, whether or not the window is showing.</summary>
    public void EnsureLoaded()
    {
        if (_loadStarted) return;
        _loadStarted = true;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        // When the databases can't be opened, App shows why.
        if (!await App.AreStoresReadyAsync()) return;
        NavView.IsHitTestVisible = true;
        try
        {
            await ViewModel.LoadCommand.ExecuteAsync(null);
            _accountsLoaded = true;
            SyncNavigationWithViewModel();
            OpenStartPage();
        }
        catch (Exception ex)
        {
            ShowError(Services.CrashReporter.Report(ex, "Loading accounts"));
        }
    }

    private void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        EnsureLoaded();
        SyncNavigationWithViewModel();
    }

    private async void UndoSend_Click(object sender, RoutedEventArgs e) => await Outbox.UndoAsync(Outbox.Undoable);

    private async void OutboxSendNow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is OutboxEntry entry) await Outbox.SendNowAsync(entry);
    }

    private async void OutboxEdit_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is OutboxEntry entry) await Outbox.UndoAsync(entry);
    }

    /// <summary>The window is up, so <see cref="ShowError"/> can show its dialog.</summary>
    public bool CanShowError => RootGrid.IsLoaded;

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
            System.Diagnostics.Debug.WriteLine($"Moth: couldn't show error dialog: {ex}");
        }
        finally
        {
            _showingError = false;
        }
    }

    private bool _showingError;

    private void SyncErrorBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        ViewModel.ErrorMessage = null;
    }

    private async void SignInAgain_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SignInAccount is { } account) await ShowAddAccountDialogAsync(account);
    }

    /// <summary>
    /// Opens the add-account dialog, or with <paramref name="again"/> the same dialog to sign in to that account
    /// again; on success shows the account's Inbox.
    /// </summary>
    public async Task ShowAddAccountDialogAsync(Core.Accounts.MailAccount? again = null)
    {
        var dialog = new AddAccountDialog(again) { XamlRoot = Content.XamlRoot };
        await dialog.ShowAsync();
        if (dialog.ViewModel.AddedAccount is { } account)
        {
            // Show the mail page straight away; folders and messages fill in as the first sync runs.
            ContentFrame.Navigate(typeof(MailPage), null, new EntranceNavigationTransitionInfo());
            await ViewModel.OnAccountAddedAsync(account);
            SyncNavigationWithViewModel();
        }
    }

    private string Describe(Exception ex, Guid accountId)
    {
        if (ex is InvalidOperationException) return ex.Message;
        var account = ViewModel.Accounts.FirstOrDefault(a => a.Id == accountId);
        return account is null ? ex.Message : MailErrorMessages.Describe(ex, account);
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
