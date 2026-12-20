using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Windows.Storage;
using WinUIMail.Core;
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
        Services = ConfigureServices();
    }

    /// <summary>The app-wide service container.</summary>
    public static IServiceProvider Services { get; private set; } = null!;

    /// <summary>The main window, once launched.</summary>
    public static MainWindow? MainWindow { get; private set; }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Create or upgrade the local mail cache before any page reads from it.
        await Services.GetRequiredService<MailStore>().InitializeAsync();

        MainWindow = new MainWindow();
        MainWindow.Activate();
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
            oauthProviders: oauthProviders));

        services.AddSingleton<MailListViewModel>();
        services.AddSingleton<ShellViewModel>();
        services.AddTransient<AccountSetupViewModel>();

        return services.BuildServiceProvider();
    }
}
