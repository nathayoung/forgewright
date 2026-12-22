using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Services;
using WinUIMail.ViewModels;

namespace WinUIMail.Views;

/// <summary>
/// Settings. Each section has its own file: SettingsPage.Reading.cs is Settings > Reading, and so on; the values
/// themselves are kept by AppSettings, split the same way.
/// </summary>
public sealed partial class SettingsPage : Page
{
    private readonly AppSettings _settings;

    public SettingsPage()
    {
        Shell = App.Services.GetRequiredService<ShellViewModel>();
        _settings = App.Services.GetRequiredService<AppSettings>();
        InitializeComponent();
        SetUpSections();

        // Each section shows its saved values (SettingsPage.<Section>.cs). On/off switches are bound in the XAML.
        ShowAppearanceSettings();
        ShowReadingSettings();
        ShowWritingSettings();
        ShowNotificationSettings();
        ShowCalendarSettings();
        ShowPackageSettings();
        ShowPeopleSettings();
        ShowTaskSettings();
        ShowTransferSettings();
        AgentsSwitch.IsOn = _settings.AgentsEnabled;

        VersionText.Text = VersionLine();

        Loaded += (_, _) =>
        {
            Shell.Accounts.CollectionChanged += Accounts_CollectionChanged;
            _settings.AccountColorChanged += Settings_AccountColorChanged;
            _settings.SettingChanged += Settings_SettingChanged;
            RebuildAccountRows();
            _ = ShowStartupStateAsync();
            _ = ShowGlanceAsync();
            _ = LoadRulesAsync();
            WatchAgents(true);
            ScrollToReadingButtons();
        };
        Unloaded += (_, _) =>
        {
            Shell.Accounts.CollectionChanged -= Accounts_CollectionChanged;
            _settings.AccountColorChanged -= Settings_AccountColorChanged;
            _settings.SettingChanged -= Settings_SettingChanged;
            WatchAgents(false);
        };
    }

    public ShellViewModel Shell { get; }

    /// <summary>"Moth 0.0.0.51022 · develop (1666e2b)": the version, and the branch and commit it was built from.</summary>
    private static string VersionLine()
    {
#if MOTH_DEV
        var text = "Moth Dev";
#else
        var v = Windows.ApplicationModel.Package.Current.Id.Version;
        // Builds made without the installer script carry version 0.0.0.0.
        var text = v is { Major: 0, Minor: 0, Build: 0, Revision: 0 }
            ? "Moth (development build)"
            : $"Moth {v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
#endif
        // Written by RecordBuildSource in WinUIMail.csproj.
        var source = typeof(SettingsPage).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().ToList();
        var branch = source.Find(a => a.Key == "MothBranch")?.Value;
        var commit = source.Find(a => a.Key == "MothCommit")?.Value?.Replace("-dirty", " + uncommitted changes");
        return branch is null ? text : $"{text} · {branch} ({commit})";
    }

    /// <summary>Widest the settings column gets; it stays centered in wider windows.</summary>
    private const double MaxContentWidth = 1000;

    /// <summary>Space kept on each side of the column.</summary>
    private const double SideMargin = 36;

    private void PageScroller_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ContentColumn.Width = Math.Max(0, Math.Min(MaxContentWidth, e.NewSize.Width - 2 * SideMargin));
    }
}
