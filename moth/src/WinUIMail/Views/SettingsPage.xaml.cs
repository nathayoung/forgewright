using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel;
using WinUIMail.Core.Appearance;
using WinUIMail.Models;
using WinUIMail.Services;
using WinUIMail.ViewModels;

namespace WinUIMail.Views;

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
        ShowEverydaySettings();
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

    /// <summary>"Moth 0.0.0.51022 · develop (1666e2b)": the version, and the branch and commit it was built from.</summary>
    private static string VersionLine()
    {
#if MOTH_DEV
        var text = "Moth Dev";
#else
        var v = Package.Current.Id.Version;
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

    public ShellViewModel Shell { get; }

    private void PackageTrackingSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        _settings.PackageTracking = PackageTrackingSwitch.IsOn;
        PackageAutoFindCard.IsEnabled = PackageNotificationsCard.IsEnabled = PackageTrackingSwitch.IsOn;
        PackageLookBackCard.IsEnabled = PackageStaleCard.IsEnabled = PackageTrackingSwitch.IsOn;
        _ = ShowGlanceAsync();
    }

    private void PackageAutoFindSwitch_Toggled(object sender, RoutedEventArgs e) =>
        _settings.PackageAutoFind = PackageAutoFindSwitch.IsOn;

    private void PackageNotificationsSwitch_Toggled(object sender, RoutedEventArgs e) =>
        _settings.PackageNotifications = PackageNotificationsSwitch.IsOn;

    /// <summary>Widest the settings column gets; it stays centered in wider windows.</summary>
    private const double MaxContentWidth = 1000;

    /// <summary>Space kept on each side of the column.</summary>
    private const double SideMargin = 36;

    private void PageScroller_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ContentColumn.Width = Math.Max(0, Math.Min(MaxContentWidth, e.NewSize.Width - 2 * SideMargin));
    }

    /// <summary>The shortcuts listed under Keyboard. Keep in step with MainWindow and MailPage key handling.</summary>
    public IReadOnlyList<ShortcutItem> Shortcuts { get; } =
    [
        new("New mail", "Ctrl+N"),
        new("Reply / reply all", "Ctrl+R", "Ctrl+Shift+R"),
        new("Forward", "Ctrl+Shift+F"),
        new("Send (in the new mail window)", "Ctrl+Enter"),
        new("Save draft (in the new mail window)", "Ctrl+S"),
        new("Search mail, or settings in Settings", "Ctrl+F", "Ctrl+E"),
        new("Mail, Calendar, People, Tasks, Packages", "Ctrl+1", "Ctrl+2", "Ctrl+3", "Ctrl+4", "Ctrl+5"),
        new("Settings", "Ctrl+,"),
        new("Check for new mail", "F5"),
        new("Delete the open message", "Delete"),
        new("Archive the open message", "Backspace"),
        new("Flag or unflag", "Insert"),
        new("Mark read / unread", "Ctrl+Q", "Ctrl+U"),
        new("Pin or unpin", "Ctrl+Shift+P"),
        new("Select every message in the list", "Ctrl+A"),
        new("Move to a folder", "Ctrl+Shift+V"),
        new("Junk / not junk", "Ctrl+Shift+J"),
        new("Undo delete, archive, junk, move or snooze", "Ctrl+Z"),
        new("Print", "Ctrl+P"),
        new("Back to the list (one pane at a time)", "Esc"),
        new("Bigger / smaller / normal message text", "Ctrl+Plus", "Ctrl+Minus", "Ctrl+0"),
    ];

    /// <summary>The accounts, each with its color.</summary>
    public ObservableCollection<AccountSettingsItem> AccountRows { get; } = [];

    private void Accounts_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildAccountRows();

    private void Settings_AccountColorChanged(object? sender, Guid accountId)
    {
        if (AccountRows.FirstOrDefault(r => r.Account.Id == accountId) is { } row)
        {
            row.ColorHex = Shell.ColorFor(row.Account);
        }
    }

    private void RebuildAccountRows()
    {
        AccountRows.Clear();
        foreach (var account in Shell.Accounts)
        {
            AccountRows.Add(new AccountSettingsItem(account, Shell.ColorFor(account), _settings.GetSignature(account.Id)));
        }
    }

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _settings.Theme = ThemeCombo.SelectedIndex switch
        {
            1 => ElementTheme.Light,
            2 => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
    }

    private void ShowAccent()
    {
        AccentDot.Fill = AccountBrushes.For(_settings.AccentColors.Base);
        AccentName.Text = _settings.Accent is { } hex ? AccountColors.FromHex(hex).Name : "Same as Windows";
        AutomationProperties.SetName(AccentButton, $"Accent color: {AccentName.Text}");
    }

    private void AccentButton_Click(object sender, RoutedEventArgs e) =>
        ColorChoiceFlyout.Show(AccentButton, _settings.Accent, ((SolidColorBrush)AccentDot.Fill).Color, hex =>
        {
            _settings.Accent = hex;
            ShowAccent();
        }, resetText: "Same as Windows");

    private void BackdropCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (BackdropCombo.SelectedIndex >= 0) _settings.Backdrop = (WindowBackdrop)BackdropCombo.SelectedIndex;
    }

    private void ReadingPaneCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReadingPaneCombo.SelectedIndex >= 0)
        {
            _settings.ReadingPane = (ReadingPanePosition)ReadingPaneCombo.SelectedIndex;
        }
    }

    private void TextSizeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TextSizeCombo.SelectedIndex >= 0)
            _settings.ReadingTextSize = (ReadingTextSize)TextSizeCombo.SelectedIndex;
    }

    private void RendererCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RendererCombo.SelectedIndex >= 0)
        {
            _settings.MessageRenderer = (MessageRenderer)RendererCombo.SelectedIndex;
            WebViewMaxCard.IsEnabled = _settings.MessageRenderer == MessageRenderer.WebView;
            if (IsLoaded) _ = ShowGlanceAsync();
        }
    }

    private void MarkReadCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MarkReadCombo.SelectedIndex >= 0)
            _settings.MarkRead = (MarkReadMode)MarkReadCombo.SelectedIndex;
    }

    private void Signature_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { Tag: AccountSettingsItem row } box && box.Text != row.Signature)
        {
            row.Signature = box.Text;
            _settings.SetSignature(row.Account.Id, box.Text);
        }
    }

    private void UndoSendCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (UndoSendCombo.SelectedIndex >= 0) _settings.UndoSendSeconds = AppSettings.UndoSendChoices[UndoSendCombo.SelectedIndex];
    }

    private void SignatureOnRepliesSwitch_Toggled(object sender, RoutedEventArgs e) =>
        _settings.SignatureOnReplies = SignatureOnRepliesSwitch.IsOn;

    private void DensityCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DensityCombo.SelectedIndex >= 0)
        {
            _settings.ListDensity = (MessageListDensity)DensityCombo.SelectedIndex;
            EnableListCards();
        }
    }

    /// <summary>Opens a menu of colors under the account's color button, with a custom color picker below.</summary>
    private void ChangeColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountSettingsItem row } button) return;

        var flyout = new Flyout();
        var swatches = new GridView
        {
            SelectionMode = ListViewSelectionMode.None,
            IsItemClickEnabled = true,
            MaxWidth = 260,
        };
        foreach (var choice in AccountColorChoice.All)
        {
            var swatch = new Grid { Width = 32, Height = 32, Tag = choice.Hex };
            swatch.Children.Add(new Ellipse { Fill = choice.Brush });
            if (choice.Hex == row.ColorHex)
            {
                // A check mark on the current color.
                swatch.Children.Add(new FontIcon
                {
                    Glyph = "\uE73E",
                    FontSize = 14,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                });
            }

            ToolTipService.SetToolTip(swatch, choice.Name);
            swatches.Items.Add(swatch);
        }

        swatches.ItemClick += (_, args) =>
        {
            var hex = args.ClickedItem switch
            {
                FrameworkElement { Tag: string h } => h,
                ContentControl { Content: FrameworkElement { Tag: string h } } => h,
                _ => null,
            };
            if (hex is not null) Apply(hex);
        };

        var custom = new HyperlinkButton { Content = "Custom color…" };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(swatches);
        panel.Children.Add(custom);
        flyout.Content = panel;

        custom.Click += (_, _) =>
        {
            var picker = new ColorPicker
            {
                IsAlphaEnabled = false,
                IsMoreButtonVisible = true,
                Color = row.Brush.Color,
            };
            var use = new Button { Content = "Use this color", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            use.Click += (_, _) => Apply($"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}");
            var customPanel = new StackPanel { Spacing = 8 };
            customPanel.Children.Add(picker);
            customPanel.Children.Add(use);
            flyout.Content = customPanel;
        };

        flyout.ShowAt(button);

        void Apply(string hex)
        {
            Shell.SetAccountColor(row.Account, hex);
            flyout.Hide();
        }
    }

    private async void AddAccount_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWindow is { } window)
        {
            await window.ShowAddAccountDialogAsync();
        }
    }

    private async void RemoveAccount_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not AccountSettingsItem { Account: var account }) return;

        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Remove {account.EmailAddress}?",
            Content = "Mail downloaded to this PC and the saved password are deleted. Nothing changes on the mail server, and you can add the account again later.",
            PrimaryButtonText = "Remove",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

        try
        {
            await Shell.RemoveAccountAsync(account);
        }
        catch (Exception ex)
        {
            Shell.ErrorMessage = $"Couldn't remove {account.EmailAddress}: {ex.Message}";
        }
    }
}
