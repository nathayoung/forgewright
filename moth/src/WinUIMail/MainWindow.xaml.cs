using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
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
        if (_outboxFlushed || !Outbox.HasDueWithin(undoWindow))
        {
            if (App.IsQuitting) DispatcherQueue.TryEnqueue(() => Application.Current.Exit());
            return;
        }

        args.Cancel = true;
        _outboxFlushed = true;
        AppWindow.Hide();
        await Outbox.FlushAsync(undoWindow);
        Close();
        if (App.IsQuitting) Application.Current.Exit();
    }

    // ------------------------------------------------------------ starts and notifications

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

    private async void UndoSend_Click(object sender, RoutedEventArgs e) => await Outbox.UndoAsync(Outbox.Undoable);

    private async void OutboxSendNow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is OutboxEntry entry) await Outbox.SendNowAsync(entry);
    }

    private async void OutboxEdit_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is OutboxEntry entry) await Outbox.UndoAsync(entry);
    }

    private readonly Services.AppSettings _settings;

    // ------------------------------------------------------------ window size

    /// <summary>Smallest window, in view pixels: the narrow layouts (one pane at a time, agenda calendar) fit this.</summary>
    private const int MinWidth = 500, MinHeight = 420;

    /// <summary>First-run window size, in view pixels.</summary>
    private const int DefaultWidth = 1280, DefaultHeight = 800;

    /// <summary>Screen pixels per view pixel on the window's display (1.5 at 150% scaling).</summary>
    private double Scale => GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) is var dpi and > 0 ? dpi / 96.0 : 1.0;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    /// <summary>Opens at the size Moth had when it last closed (maximized too), kept on the screen.</summary>
    private void RestoreWindowSize()
    {
        var scale = Scale;
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(MinWidth * scale);
            presenter.PreferredMinimumHeight = (int)(MinHeight * scale);
        }

        var (width, height) = _settings.WindowSize ?? ((int)(DefaultWidth * scale), (int)(DefaultHeight * scale));
        var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
        width = Math.Clamp(width, (int)(MinWidth * scale), Math.Max((int)(MinWidth * scale), area.Width));
        height = Math.Clamp(height, (int)(MinHeight * scale), Math.Max((int)(MinHeight * scale), area.Height));
        AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));

        if (_settings.WindowMaximized && AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p) p.Maximize();
    }

    private void SaveWindowSize()
    {
        try
        {
            if (AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter presenter) return;
            _settings.WindowMaximized = presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Maximized;
            // A maximized or minimized window's size isn't the one to come back to.
            if (presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Restored)
                _settings.WindowSize = (AppWindow.Size.Width, AppWindow.Size.Height);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"WinUIMail: couldn't save the window size: {ex}");
        }
    }

    /// <summary>
    /// Narrow windows: the folder pane tucks away (the title bar button opens it over the page)
    /// and the search box shrinks, so the mail and calendar get the room.
    /// </summary>
    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        var overlay = width < Core.Appearance.AdaptiveLayout.FolderPaneOverlayWidth;
        var mode = overlay ? NavigationViewPaneDisplayMode.LeftMinimal : NavigationViewPaneDisplayMode.Left;
        if (NavView.PaneDisplayMode != mode)
        {
            _switchingPaneMode = true;
            NavView.PaneDisplayMode = mode;
            NavView.IsPaneOpen = !overlay && _settings.FolderPaneOpen;
            _switchingPaneMode = false;
        }

        SearchBox.MinWidth = width switch
        {
            >= 1000 => 320,
            >= 700 => 220,
            _ => 140,
        };
    }

    private bool _switchingPaneMode;

    /// <summary>App-wide shortcuts (listed in Settings): search, mail, calendar, settings.</summary>
    private void AddShortcuts()
    {
        RootGrid.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        Add(Windows.System.VirtualKey.F, () => SearchBox.Focus(FocusState.Keyboard));
        Add(Windows.System.VirtualKey.E, () => SearchBox.Focus(FocusState.Keyboard));
        Add(Windows.System.VirtualKey.Number1, ShowMail);
        Add(Windows.System.VirtualKey.Number2, () => ShowCalendar(null));
        // The numbers follow the order in the pane. They stay the same when a page is turned off.
        Add(Windows.System.VirtualKey.Number3, () =>
        {
            if (ViewModel.People.IsEnabled) ShowPeople();
        });
        Add(Windows.System.VirtualKey.Number4, () =>
        {
            if (ViewModel.Tasks.IsEnabled) ShowTasks();
        });
        Add(Windows.System.VirtualKey.Number5, () =>
        {
            if (ViewModel.Packages.IsEnabled) ShowPackages();
        });
        Add((Windows.System.VirtualKey)188 /* comma */, () => NavView.SelectedItem = NavView.SettingsItem);
        Add(Windows.System.VirtualKey.N, NewMail);

        void Add(Windows.System.VirtualKey key, Action action)
        {
            var accelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = key, Modifiers = Windows.System.VirtualKeyModifiers.Control };
            accelerator.Invoked += (_, args) =>
            {
                args.Handled = true;
                if (App.StoresReady.IsCompletedSuccessfully) action();
            };
            RootGrid.KeyboardAccelerators.Add(accelerator);
        }
    }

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

    /// <summary>Remembers whether the person keeps the folder pane open in wide windows.</summary>
    private void NavView_PaneChanged(NavigationView sender, object args)
    {
        if (_switchingPaneMode || sender.PaneDisplayMode != NavigationViewPaneDisplayMode.Left) return;
        _settings.FolderPaneOpen = sender.IsPaneOpen;
    }

    private bool IsOnSettings => ContentFrame.CurrentSourcePageType == typeof(SettingsPage);

    private bool IsOnCalendar => ContentFrame.CurrentSourcePageType == typeof(CalendarPage);

    private bool IsOnPackages => ContentFrame.CurrentSourcePageType == typeof(PackagesPage);

    private bool IsOnPeople => ContentFrame.CurrentSourcePageType == typeof(PeoplePage);

    private bool IsOnTasks => ContentFrame.CurrentSourcePageType == typeof(TasksPage);

    private void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        EnsureLoaded();
        SyncNavigationWithViewModel();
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
            System.Diagnostics.Debug.WriteLine($"WinUIMail: couldn't show error dialog: {ex}");
        }
        finally
        {
            _showingError = false;
        }
    }

    private bool _showingError;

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

    /// <summary>In Settings the search box finds settings; going back to another page brings back the mail search.</summary>
    private void ShowSearchKind()
    {
        var name = IsOnSettings ? "Search settings" : "Search mail";
        if (SearchBox.PlaceholderText == name) return;
        SearchBox.PlaceholderText = name;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SearchBox, name);
        SearchBox.ItemsSource = null;
        SearchBox.Text = IsOnSettings ? "" : ViewModel.SearchText;
    }

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (ContentFrame.Content is not SettingsPage page)
        {
            ViewModel.SearchText = sender.Text;
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) ShowSearchHints();
            return;
        }

        var text = sender.Text.Trim();
        if (text.Length == 0)
        {
            sender.ItemsSource = null;
            return;
        }

        var matches = page.FindSettings(text).ToList();
        if (ViewModel.HasAccounts) matches.Add(new SettingsMatch(new("", $"Search mail for \u201C{text}\u201D")));
        sender.ItemsSource = matches;
    }

    private static readonly List<SettingsMatch> SearchHints =
        [.. Core.Search.MailSearch.Hints.Select(h => new SettingsMatch(new(h.Meaning, h.Text)))];

    private void SearchBox_GotFocus(object sender, RoutedEventArgs e) => ShowSearchHints();

    /// <summary>Under the empty mail search box: the words that narrow a search, such as from: and is:unread.</summary>
    private void ShowSearchHints()
    {
        if (IsOnSettings) return;
        var show = SearchBox.Text.Length == 0 && ViewModel.HasAccounts;
        SearchBox.ItemsSource = show ? SearchHints : null;
        SearchBox.IsSuggestionListOpen = show;
    }

    /// <summary>Puts a hint in the search box with the cursor after it, ready to type the rest.</summary>
    private void UseSearchHint(string text)
    {
        SearchBox.ItemsSource = null;
        SearchBox.Text = text;
        SearchBox.Focus(FocusState.Keyboard);
        if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Content.XamlRoot) is TextBox box) box.SelectionStart = box.Text.Length;
    }

    /// <summary>Enter, the search icon or a line under the box: go to the setting, or search mail now.</summary>
    private async void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (ContentFrame.Content is SettingsPage page)
        {
            if (string.IsNullOrWhiteSpace(args.QueryText)) return;
            if ((args.ChosenSuggestion as SettingsMatch ?? page.FindSettings(args.QueryText).FirstOrDefault()) is { Card: not null } match)
            {
                sender.Text = "";
                sender.IsSuggestionListOpen = false;
                page.ShowSetting(match);
                return;
            }
        }

        else if (args.ChosenSuggestion is SettingsMatch hint)
        {
            UseSearchHint(hint.Name);
            return;
        }

        await SearchMailAsync(args.QueryText);
    }

    /// <summary>Goes to mail and searches it (from the search box, or "See all mail" on the People page).</summary>
    public async Task SearchMailAsync(string query)
    {
        if (!ViewModel.HasAccounts) return;
        ViewModel.SearchText = query; // it isn't there yet when it doesn't come from the box on the mail page
        if (ContentFrame.CurrentSourcePageType != typeof(MailPage))
        {
            NavView.SelectedItem = ViewModel.SelectedFolder;
            ContentFrame.Navigate(typeof(MailPage), null, new EntranceNavigationTransitionInfo());
        }

        await ViewModel.SearchNowAsync(query);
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

    private void Tasks_Click(object sender, RoutedEventArgs e) => ShowTasks();

    /// <summary>Brings Moth to the front on Settings (from a "Change templates…" menu item, for one).</summary>
    public void ShowSettings(string section)
    {
        if (ContentFrame.Content is SettingsPage page) page.ShowSection(section);
        else SettingsPage.OpenAt = section;
        NavView.SelectedItem = NavView.SettingsItem;
        Activate();
    }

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

    /// <summary>Opens the People page on whoever has this address, saved or not (from a message).</summary>
    public async Task ShowPersonAsync(Core.Model.EmailAddress address)
    {
        ShowPeople();
        await ViewModel.People.ShowAddressAsync(address);
    }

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

    /// <summary>Opens Settings at the list of buttons above a message.</summary>
    public void OpenReadingButtonSettings()
    {
        SettingsPage.OpenAt = SettingsPage.ReadingName;
        SettingsPage.OpenAtReadingButtons = true;
        NavView.SelectedItem = NavView.SettingsItem;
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
        if (ViewModel.MailList.DraggedMessages is { Count: > 0 } messages)
        {
            AcceptIf(e, target is not null && messages.All(m => ViewModel.MailList.CanMoveTo(m, target)),
                target is null ? null : $"Move to {target.Name}");
            return;
        }

        AcceptIf(e, _draggedFolder is { } dragged && target is not null && ViewModel.CanMoveFolder(dragged, target),
            target is null ? null : $"Move into {target.Name}");
    }

    private async void Folder_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (ViewModel.MailList.DraggedMessages is { Count: > 0 } messages &&
            (sender as FrameworkElement)?.Tag is FolderItem folder)
        {
            ViewModel.MailList.DraggedMessages = null;
            foreach (var message in messages) await ViewModel.MailList.MoveToFolderAsync(message, folder);
            return;
        }

        if (_draggedFolder is { } dragged && (sender as FrameworkElement)?.Tag is FolderItem target)
        {
            _draggedFolder = null;
            await MoveFolderAsync(dragged, target);
        }
    }

    private void AccountHeader_DragOver(object sender, DragEventArgs e)
    {
        var header = (sender as FrameworkElement)?.Tag as AccountNavItem;
        AcceptIf(e, _draggedFolder is { } dragged && header is not null && dragged.AccountId == header.AccountId &&
            ViewModel.CanMoveFolder(dragged, null), "Move to the top level");
    }

    private async void AccountHeader_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_draggedFolder is { } dragged && (sender as FrameworkElement)?.Tag is AccountNavItem header &&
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

    // ------------------------------------------------------------ folder menu

    private async void MarkFolderRead_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is FolderItem folder)
            await RunFolderActionAsync(folder, "Couldn't mark the folder read", () => ViewModel.MarkFolderReadAsync(folder));
    }

    private async void EmptyFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FolderItem folder || Content?.XamlRoot is null) return;
        var confirm = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = $"Empty {folder.Name}?",
            Content = new TextBlock
            {
                Text = $"Everything in {folder.Name} ({folder.AccountEmail}) is deleted for good, on the server too. This can't be undone.",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "Empty",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        await RunFolderActionAsync(folder, "Couldn't empty the folder", () => ViewModel.EmptyFolderAsync(folder));
    }

    private async void NewTopFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is AccountNavItem header) await NewFolderAsync(header.AccountId, null);
    }

    private async void NewFolderBeside_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is FolderItem folder) await NewFolderAsync(folder.AccountId, null);
    }

    private async void NewSubfolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is FolderItem folder) await NewFolderAsync(folder.AccountId, folder);
    }

    private async Task NewFolderAsync(Guid accountId, FolderItem? parent)
    {
        var name = await AskNameAsync(parent is null ? "New folder" : $"New folder in {parent.Name}", "", "Create");
        if (name is null) return;
        try
        {
            await ViewModel.CreateFolderAsync(accountId, parent, name);
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Couldn't make the folder", Describe(ex, accountId));
        }
    }

    private async void RenameFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FolderItem folder) return;
        var name = await AskNameAsync($"Rename {folder.Name}", folder.Name, "Rename");
        if (name is null || name == folder.Name) return;
        await RunFolderActionAsync(folder, "Couldn't rename the folder", () => ViewModel.RenameFolderAsync(folder, name));
    }

    private async void DeleteFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FolderItem folder || Content?.XamlRoot is null) return;
        var confirm = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = $"Delete {folder.Name}?",
            Content = new TextBlock
            {
                Text = $"The folder, its subfolders and all the mail in them are deleted on the server ({folder.AccountEmail}). This can't be undone.",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        await RunFolderActionAsync(folder, "Couldn't delete the folder", () => ViewModel.DeleteFolderAsync(folder));
    }

    private async Task RunFolderActionAsync(FolderItem folder, string failTitle, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            await ShowMessageAsync(failTitle, Describe(ex, folder.AccountId));
        }
    }

    private string Describe(Exception ex, Guid accountId)
    {
        if (ex is InvalidOperationException) return ex.Message;
        var account = ViewModel.Accounts.FirstOrDefault(a => a.Id == accountId);
        return account is null ? ex.Message : MailErrorMessages.Describe(ex, account);
    }

    /// <summary>A small dialog asking for a folder name. Null if cancelled.</summary>
    private async Task<string?> AskNameAsync(string title, string current, string action)
    {
        if (Content?.XamlRoot is null) return null;
        var box = new TextBox { Text = current, PlaceholderText = "Folder name", MinWidth = 300 };
        box.SelectAll();
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = title,
            Content = box,
            PrimaryButtonText = action,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0;
        dialog.IsPrimaryButtonEnabled = current.Trim().Length > 0;
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? box.Text.Trim() : null;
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
