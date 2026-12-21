using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Windows.Storage;
using WinUIMail.Core;
using WinUIMail.Core.Calendar;
using WinUIMail.Core.Contacts;
using WinUIMail.Core.Online;
using WinUIMail.Core.Todo;
using WinUIMail.Core.Shipping;
using WinUIMail.Core.Security;
using WinUIMail.Core.Storage;
using WinUIMail.Services;
using WinUIMail.ViewModels;

namespace WinUIMail;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();

        // Record every error nobody caught, so a crash leaves a trail (see CrashReporter.LogPath).
        UnhandledException += App_UnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            CrashReporter.Report(e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString()), "AppDomain");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashReporter.Report(e.Exception, "Background task");
            e.SetObserved();
        };

        Services = ConfigureServices();
        StartupTimer.Mark("app");
        _ = StartupTimer.WriteLaterAsync();
    }

    /// <summary>The app-wide service container.</summary>
    public static IServiceProvider Services { get; private set; } = null!;

    /// <summary>The main window, once launched.</summary>
    public static MainWindow? MainWindow { get; private set; }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Before anything else: lets clicks on reminder notifications reach Moth.
        ReminderNotifier.Register();

        try
        {
            // Create or upgrade the local databases while the window opens. Everything that reads them waits for this.
            StoresReady = Task.Run(InitializeStoresAsync);

            var settings = Services.GetRequiredService<AppSettings>();
            settings.ApplyToCore();
            settings.ApplyLook();
            var activation = Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs();
            MainWindow = new MainWindow();
            if (StartsHidden(activation, settings))
            {
                // Started at sign-in (or for a notification button): run in the background, no window yet.
                MainWindow.EnsureLoaded();
            }
            else
            {
                MainWindow.Activate();
                StartupTimer.Mark("window");
                StartupTimer.MarkWhenDrawn("frame");
            }

            await StoresReady;

            // Event reminders as Windows notifications, while Moth runs.
            Services.GetRequiredService<ReminderNotifier>().Start(MainWindow.DispatcherQueue);

            // Sends what waits in the Outbox (undo send, Send later, or mail written offline).
            Services.GetRequiredService<OutboxViewModel>().Start(MainWindow.DispatcherQueue);

            // The icon by the clock, the taskbar badge and menu, and the Windows widget.
            SetUpTrayIcon(settings);
            var shell = Services.GetRequiredService<ShellViewModel>();
            shell.InboxUnreadChanged += (_, unread) => OnInboxUnreadChanged(unread, settings);
            shell.InboxUnreadChanged += (_, _) => _ = Widgets.MothWidgetProvider.Instance.RefreshAllAsync();
            settings.TaskbarBadgeChanged += (_, _) => OnInboxUnreadChanged(shell.InboxUnread, settings);
            _ = WindowsShell.SetUpJumpListAsync(settings.PackageTracking, settings.ContactsEnabled, settings.TasksEnabled);
            Widgets.WidgetComServer.RegisterInProcess();
            if (settings.AgentsEnabled) Services.GetRequiredService<Agents.AgentHost>().Set(true);

            HandleActivation(activation, firstStart: true);
            RunPendingActivations();
        }
        catch (Exception ex)
        {
            ShowErrorText(CrashReporter.Report(ex, "Startup"));
        }
    }

    /// <summary>Done when every local database is created and up to date; failed when one can't be opened.</summary>
    public static Task StoresReady { get; private set; } = Task.CompletedTask;

    private static async Task InitializeStoresAsync()
    {
        await Task.WhenAll(
            Services.GetRequiredService<MailStore>().InitializeAsync(),
            Services.GetRequiredService<CalendarStore>().InitializeAsync(),
            Services.GetRequiredService<PackageStore>().InitializeAsync(),
            Services.GetRequiredService<ContactStore>().InitializeAsync(),
            Services.GetRequiredService<TodoStore>().InitializeAsync());
        StartupTimer.Mark("stores");
    }

    /// <summary>Waits for <see cref="StoresReady"/>. False when it failed; OnLaunched shows that error.</summary>
    public static async Task<bool> AreStoresReadyAsync()
    {
        try
        {
            await StoresReady;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Shows an error in the main window, or in a window of its own while there is none on screen.</summary>
    private static void ShowErrorText(string text)
    {
        if (MainWindow is { CanShowError: true } window) window.ShowError(text);
        else ShowStartupError(text);
    }

    private void App_UnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        var text = CrashReporter.Report(e.Exception, "Unhandled");

        // Keep running and show the error once the main window is up; before that, show it on its own.
        e.Handled = true;
        ShowErrorText(text);
    }

    /// <summary>A bare window with the error text, for failures before the main window exists.</summary>
    private static void ShowStartupError(string text)
    {
        var window = new Window { Title = "Moth couldn't start" };
        window.Content = new Microsoft.UI.Xaml.Controls.ScrollViewer
        {
            Padding = new Thickness(24),
            Content = new Microsoft.UI.Xaml.Controls.TextBlock
            {
                Text = $"Moth couldn't start. This text is also saved in {CrashReporter.LogPath}{Environment.NewLine}{Environment.NewLine}{text}",
                IsTextSelectionEnabled = true,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
            },
        };
        window.Activate();
    }

    private static ServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        // Mail cache: a SQLite file in the app's private data folder
        // (%LOCALAPPDATA%\Packages\<package>\LocalState\mail.db). Passwords are not in it.
        var databasePath = Path.Combine(ApplicationData.Current.LocalFolder.Path, "mail.db");
        services.AddSingleton(new MailStore(databasePath));

        // Passwords: Windows Credential Manager.
        services.AddSingleton<ICredentialStore, PasswordVaultCredentialStore>();

        // "Sign in with Microsoft/Google": only the ones set up in oauth-clients.json (docs/sign-in-setup.md).
        var oauth = OAuthClientSettings.Load(AppContext.BaseDirectory);
        var oauthProviders = new List<IOAuthProvider>();
        if (oauth.MicrosoftClientId is { } msClient)
        {
            oauthProviders.Add(new MicrosoftOAuthProvider(msClient,
                () => MainWindow is { } w ? WinRT.Interop.WindowNative.GetWindowHandle(w) : IntPtr.Zero,
                ApplicationData.Current.LocalFolder.Path));
        }
        if (oauth is { GoogleClientId: { } gId, GoogleClientSecret: { } gSecret })
        {
            oauthProviders.Add(new GoogleOAuthProvider(
                new GoogleOAuthOptions { ClientId = gId, ClientSecret = gSecret },
                async uri => await Windows.System.Launcher.LaunchUriAsync(uri)));
        }

        services.AddSingleton(sp => new MailService(
            sp.GetRequiredService<MailStore>(),
            sp.GetRequiredService<ICredentialStore>(),
            syncOptions: sp.GetRequiredService<AppSettings>().SyncOptions,
            oauthProviders: oauthProviders));

        // Calendar copy: calendar.db next to mail.db. Uses the same Microsoft/Google sign-ins as mail.
        services.AddSingleton(new CalendarStore(Path.Combine(ApplicationData.Current.LocalFolder.Path, "calendar.db")));
        services.AddSingleton(sp => new CalendarService(
            sp.GetRequiredService<CalendarStore>(),
            sp.GetRequiredService<ICredentialStore>(),
            oauthProviders.OfType<ICalendarAccess>()));

        // Contacts: contacts.db next to mail.db. Uses the same Microsoft/Google sign-ins as mail.
        services.AddSingleton(new ContactStore(Path.Combine(ApplicationData.Current.LocalFolder.Path, "contacts.db")));
        services.AddSingleton(sp => new ContactsService(
            sp.GetRequiredService<ContactStore>(),
            sp.GetRequiredService<ICredentialStore>(),
            oauthProviders.OfType<IFeatureAccess>()));

        // Tasks: tasks.db next to mail.db. Microsoft To Do and Google Tasks through the same sign-ins.
        services.AddSingleton(new TodoStore(Path.Combine(ApplicationData.Current.LocalFolder.Path, "tasks.db")));
        services.AddSingleton(sp => new TodoService(
            sp.GetRequiredService<TodoStore>(),
            sp.GetRequiredService<ICredentialStore>(),
            oauthProviders.OfType<IFeatureAccess>()));

        // Packages: packages.db next to mail.db. Found by reading shipping emails on this PC; no carrier is contacted.
        services.AddSingleton(new PackageStore(Path.Combine(ApplicationData.Current.LocalFolder.Path, "packages.db")));
        services.AddSingleton(sp => new PackageTracker(
            sp.GetRequiredService<PackageStore>(),
            new MailServicePackageSource(sp.GetRequiredService<MailService>())));

        // Templates and quick replies: templates.json next to mail.db.
        services.AddSingleton(new WinUIMail.Core.Sending.TemplateStore(Path.Combine(ApplicationData.Current.LocalFolder.Path, "templates.json")));

        // The person's own AI agents, if they turned that on: agents.db next to mail.db, made when first used.
        services.AddSingleton(new Core.Agents.AgentStore(Path.Combine(ApplicationData.Current.LocalFolder.Path, "agents.db")));
        services.AddSingleton(sp => new Core.Agents.AgentReader(sp.GetRequiredService<MailService>(),
            sp.GetRequiredService<CalendarStore>(), sp.GetRequiredService<TodoStore>()));
        services.AddSingleton<Agents.AgentHost>();

        // Theme, reading pane and account colors (Windows app settings store).
        services.AddSingleton<AppSettings>();
        services.AddSingleton<ReadAloud>();

        services.AddSingleton<MailListViewModel>();
        services.AddSingleton<OutboxViewModel>();
        services.AddSingleton<CalendarViewModel>();
        services.AddSingleton<PackagesViewModel>();
        services.AddSingleton<PeopleViewModel>();
        services.AddSingleton<TasksViewModel>();
        services.AddSingleton(sp => new CalendarReminders(sp.GetRequiredService<CalendarStore>()));
        services.AddSingleton<ReminderNotifier>();
        services.AddSingleton<ShellViewModel>();
        services.AddTransient<AccountSetupViewModel>();

        return services.BuildServiceProvider();
    }
}
