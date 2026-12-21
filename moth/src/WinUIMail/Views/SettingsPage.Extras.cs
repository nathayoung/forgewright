using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core;
using WinUIMail.Core.Mail;
using WinUIMail.Services;

namespace WinUIMail.Views;

// Settings > Reading (conversations), Notifications and background, and Rules.
public sealed partial class SettingsPage
{
    private bool _settingStartup;

    private void ConversationSwitch_Toggled(object sender, RoutedEventArgs e) =>
        _settings.ConversationView = ConversationSwitch.IsOn;

    private void NewMailAlertsSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        _settings.NewMailAlerts = NewMailAlertsSwitch.IsOn;
        _ = ShowGlanceAsync();
    }

    private void RunInBackgroundSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_settings.RunInBackground == RunInBackgroundSwitch.IsOn) return;
        _settings.RunInBackground = RunInBackgroundSwitch.IsOn;
        App.RunInBackgroundChanged(RunInBackgroundSwitch.IsOn);
        _ = ShowGlanceAsync();
    }

    /// <summary>Fills the number pickers (snooze times, download size, calendar and package numbers) and saves picks.</summary>
    private void FillNumberChoices()
    {
        static string Hour(int h) => new DateTime(2000, 1, 1, h % 24, 0, 0).ToString("t");
        static string Minutes(int m) => m == 0 ? "Only when I press Refresh" : m == 60 ? "Every hour" : $"Every {m} minutes";
        static string Length(int m) => m < 60 ? $"{m} minutes" : m == 60 ? "1 hour" : m % 60 == 0 ? $"{m / 60} hours" : $"{m / 60.0:0.#} hours";

        Bind(SnoozeLaterCombo, AppSettings.SnoozeLaterChoices, h => h == 1 ? "1 hour" : $"{h} hours", _settings.SnoozeLaterHours, v => _settings.SnoozeLaterHours = v);
        Bind(SnoozeMorningCombo, AppSettings.SnoozeMorningChoices, Hour, _settings.SnoozeMorningHour, v => _settings.SnoozeMorningHour = v);
        Bind(SnoozeWeekendCombo, AppSettings.SnoozeWeekendChoices, Hour, _settings.SnoozeWeekendHour, v => _settings.SnoozeWeekendHour = v);
        Bind(MailDownloadCombo, AppSettings.MailDownloadChoices, n => $"Newest {n:N0}", _settings.MailDownloadCount, v => _settings.MailDownloadCount = v);
        Bind(CalendarSyncCombo, AppSettings.CalendarSyncChoices, Minutes, _settings.CalendarSyncMinutes, v => _settings.CalendarSyncMinutes = v);
        Bind(EventLengthCombo, AppSettings.EventLengthChoices, Length, _settings.EventLengthMinutes, v => _settings.EventLengthMinutes = v);
        Bind(EventStartCombo, AppSettings.EventStartChoices, Hour, _settings.EventStartHour, v => _settings.EventStartHour = v);
        Bind(PackageLookBackCombo, AppSettings.PackageLookBackChoices, d => $"{d} days", _settings.PackageLookBackDays, v => _settings.PackageLookBackDays = v);
        Bind(WebViewMaxCombo, AppSettings.WebViewMaxKbChoices, WebViewSize, _settings.WebViewMaxKb, v => _settings.WebViewMaxKb = v);
        Bind(PackageStaleCombo, AppSettings.PackageStaleChoices, d => $"{d} days", _settings.PackageStaleDays, v => _settings.PackageStaleDays = v);
    }

    /// <summary>"500 KB", "1 MB", "1.5 MB"...</summary>
    internal static string WebViewSize(int kb) => kb < 1000 ? $"{kb} KB" : $"{kb / 1000.0:0.#} MB";

    private void Bind(ComboBox box, IReadOnlyList<int> choices, Func<int, string> label, int current, Action<int> save)
    {
        foreach (var c in choices) box.Items.Add(label(c));
        box.SelectedIndex = Math.Max(0, choices.ToList().IndexOf(current));
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex < 0) return;
            save(choices[box.SelectedIndex]);
            _ = ShowGlanceAsync();
        };
    }

    private void MatchCalendarColorsSwitch_Toggled(object sender, RoutedEventArgs e) =>
        _settings.MatchCalendarColors = MatchCalendarColorsSwitch.IsOn;

    private void LiveInboxSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        _settings.LiveInbox = LiveInboxSwitch.IsOn;
        _ = ShowGlanceAsync();
    }

    private void SyncIntervalCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SyncIntervalCombo.SelectedIndex >= 0)
        {
            _settings.SyncIntervalMinutes = AppSettings.SyncIntervalChoices[SyncIntervalCombo.SelectedIndex];
            _ = ShowGlanceAsync();
        }
    }

    private void SwipeSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        _settings.SwipeEnabled = SwipeSwitch.IsOn;
        SwipeRightCard.IsEnabled = SwipeLeftCard.IsEnabled = SwipeSwitch.IsOn;
    }

    private void SwipeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SwipeRightCombo.SelectedIndex >= 0) _settings.SwipeRight = (SwipeAction)SwipeRightCombo.SelectedIndex;
        if (SwipeLeftCombo.SelectedIndex >= 0) _settings.SwipeLeft = (SwipeAction)SwipeLeftCombo.SelectedIndex;
    }

    private void TaskbarBadgeSwitch_Toggled(object sender, RoutedEventArgs e) =>
        _settings.TaskbarBadge = TaskbarBadgeSwitch.IsOn;

    private async Task ShowStartupStateAsync(StartupState? known = null)
    {
        var state = known ?? await WindowsShell.GetStartWithWindowsAsync();
        _settingStartup = true;
        StartupSwitch.IsOn = state == StartupState.On;
        _settingStartup = false;
        StartupSwitch.IsEnabled = state is StartupState.On or StartupState.Off;
        StartupCard.Description = state switch
        {
            StartupState.TurnedOffInWindows => "Turned off in Windows Settings > Apps > Startup. Turn it back on there.",
            StartupState.Blocked => "Your organization decides this on this PC.",
            _ => "Moth starts without a window, ready for new mail",
        };
    }

    private async void StartupSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_settingStartup) return;
        StartupSwitch.IsEnabled = false;
        var state = await WindowsShell.SetStartWithWindowsAsync(StartupSwitch.IsOn);
        await ShowStartupStateAsync(state);
        await ShowGlanceAsync();
    }

    // ----- Rules -----

    private List<MailRule> _rules = [];

    private MailService Mail => App.Services.GetRequiredService<MailService>();

    private async Task LoadRulesAsync()
    {
        try
        {
            _rules = [.. await Mail.GetRulesAsync()];
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Loading rules");
            _rules = [];
        }
        ShowRules();
        _ = ShowGlanceAsync();
    }

    private void ShowRules()
    {
        RulesList.Children.Clear();
        RunRulesButton.IsEnabled = _rules.Count > 0;
        if (_rules.Count == 0)
        {
            RulesList.Children.Add(new TextBlock
            {
                Text = "No rules yet. Add one to move, mark or delete new mail automatically, such as everything from a shop going to a Shopping folder.",
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            });
            return;
        }

        for (var i = 0; i < _rules.Count; i++)
        {
            var rule = _rules[i];
            var index = i;
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var on = new CheckBox { IsChecked = rule.Enabled, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(on, "Rule is on");
            on.Click += async (_, _) => await SaveRuleAsync(rule with { Enabled = on.IsChecked == true });
            row.Children.Add(on);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = rule.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock
            {
                Text = Describe(rule),
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            });
            Grid.SetColumn(text, 1);
            row.Children.Add(text);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            buttons.Children.Add(IconButton("\uE70E", "Move up", index > 0, () => MoveRuleAsync(index, -1)));
            buttons.Children.Add(IconButton("\uE70D", "Move down", index < _rules.Count - 1, () => MoveRuleAsync(index, 1)));
            buttons.Children.Add(IconButton("\uE70F", "Edit", true, () => EditRuleAsync(rule)));
            buttons.Children.Add(IconButton("\uE74D", "Delete", true, () => DeleteRuleAsync(rule)));
            Grid.SetColumn(buttons, 2);
            row.Children.Add(buttons);
            RulesList.Children.Add(row);
        }
    }

    private string Describe(MailRule rule)
    {
        var where = rule.AccountId is { } id
            ? Shell.Accounts.FirstOrDefault(a => a.Id == id)?.EmailAddress ?? "a removed account"
            : "every account";
        return $"{rule.Describe()} ({where})";
    }

    private static Button IconButton(string glyph, string name, bool enabled, Func<Task> action)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 14 },
            IsEnabled = enabled,
            Padding = new Thickness(8),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(button, name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        button.Click += async (_, _) => await action();
        return button;
    }

    private async void AddRuleButton_Click(object sender, RoutedEventArgs e) => await EditRuleAsync(null);

    private async Task EditRuleAsync(MailRule? rule)
    {
        var edited = await RuleEditor.EditAsync(XamlRoot, rule, [.. Shell.Accounts], Mail);
        if (edited is null) return;
        if (rule is null) edited = edited with { Order = _rules.Count == 0 ? 0 : _rules.Max(r => r.Order) + 1 };
        await SaveRuleAsync(edited);
    }

    private async Task SaveRuleAsync(MailRule rule)
    {
        try
        {
            await Mail.SaveRuleAsync(rule);
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Saving a rule");
        }
        await LoadRulesAsync();
    }

    private async Task DeleteRuleAsync(MailRule rule)
    {
        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Delete this rule?",
            Content = rule.Name,
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        await Mail.DeleteRuleAsync(rule.Id);
        await LoadRulesAsync();
    }

    private async Task MoveRuleAsync(int index, int step)
    {
        var other = index + step;
        if (other < 0 || other >= _rules.Count) return;
        (_rules[index], _rules[other]) = (_rules[other], _rules[index]);
        await Mail.ReorderRulesAsync([.. _rules.Select(r => r.Id)]);
        await LoadRulesAsync();
    }

    private async void RunRulesButton_Click(object sender, RoutedEventArgs e)
    {
        RunRulesButton.IsEnabled = false;
        string message;
        try
        {
            var changed = await Mail.RunRulesNowAsync();
            message = changed switch
            {
                0 => "No messages in your Inbox matched.",
                1 => "1 message was sorted.",
                _ => $"{changed} messages were sorted.",
            };
            if (changed > 0) _ = Shell.RefreshAfterRulesAsync();
        }
        catch (Exception ex)
        {
            message = $"The rules couldn't run: {ex.Message}";
        }
        RunRulesButton.IsEnabled = true;
        await new ContentDialog { XamlRoot = XamlRoot, Title = "Rules", Content = message, CloseButtonText = "OK" }.ShowAsync();
    }
}
