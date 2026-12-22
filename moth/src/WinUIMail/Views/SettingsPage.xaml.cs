using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core.Appearance;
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

        ThemeCombo.SelectedIndex = _settings.Theme switch
        {
            ElementTheme.Light => 1,
            ElementTheme.Dark => 2,
            _ => 0,
        };
        ShowAccent();
        ShowReadingButtons();
        ShowNotificationButtons();
        ReadingButtonRows.CollectionChanged += (_, _) => SaveReadingButtons();
        BackdropCombo.SelectedIndex = (int)_settings.Backdrop;
        ReadingPaneCombo.SelectedIndex = (int)_settings.ReadingPane;
        DensityCombo.SelectedIndex = (int)_settings.ListDensity;
        MarkReadCombo.SelectedIndex = (int)_settings.MarkRead;
        RendererCombo.SelectedIndex = (int)_settings.MessageRenderer;
        WebViewMaxCard.IsEnabled = _settings.MessageRenderer == MessageRenderer.WebView;
        SignatureOnRepliesSwitch.IsOn = _settings.SignatureOnReplies;
        UndoSendCombo.SelectedIndex = AppSettings.UndoSendChoices.ToList().IndexOf(_settings.UndoSendSeconds);
        TextSizeCombo.SelectedIndex = (int)_settings.ReadingTextSize;
        PackageTrackingSwitch.IsOn = _settings.PackageTracking;
        PackageAutoFindSwitch.IsOn = _settings.PackageAutoFind;
        PackageNotificationsSwitch.IsOn = _settings.PackageNotifications;
        PackageAutoFindCard.IsEnabled = PackageNotificationsCard.IsEnabled = _settings.PackageTracking;
        PackageLookBackCard.IsEnabled = PackageStaleCard.IsEnabled = _settings.PackageTracking;
        ConversationSwitch.IsOn = _settings.ConversationView;
        NewMailAlertsSwitch.IsOn = _settings.NewMailAlerts;
        RunInBackgroundSwitch.IsOn = _settings.RunInBackground;
        TaskbarBadgeSwitch.IsOn = _settings.TaskbarBadge;
        SwipeSwitch.IsOn = _settings.SwipeEnabled;
        LiveInboxSwitch.IsOn = _settings.LiveInbox;
        MatchCalendarColorsSwitch.IsOn = _settings.MatchCalendarColors;
        AgentsSwitch.IsOn = _settings.AgentsEnabled;
        FillNumberChoices();
        ShowPeopleSettings();
        ShowSavedChoices();
        ShowTaskSettings();
        ShowTemplateSettings();
        ShowTransferSettings();
        SyncIntervalCombo.SelectedIndex = AppSettings.SyncIntervalChoices.ToList().IndexOf(_settings.SyncIntervalMinutes);
        SwipeRightCombo.SelectedIndex = (int)_settings.SwipeRight;
        SwipeLeftCombo.SelectedIndex = (int)_settings.SwipeLeft;
        SwipeRightCard.IsEnabled = SwipeLeftCard.IsEnabled = _settings.SwipeEnabled;

        VersionText.Text = VersionLine();

        Loaded += (_, _) =>
        {
            Shell.Accounts.CollectionChanged += Accounts_CollectionChanged;
            _settings.AccountColorChanged += Settings_AccountColorChanged;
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
