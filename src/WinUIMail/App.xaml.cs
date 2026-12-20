using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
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
    public static Window? MainWindow { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        MainWindow = new MainWindow();
        MainWindow.Activate();
    }

    private static ServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        // Placeholder data until a real account backend lands.
        services.AddSingleton<IMailService, SampleMailService>();

        services.AddSingleton<MailListViewModel>();
        services.AddSingleton<ShellViewModel>();

        return services.BuildServiceProvider();
    }
}
