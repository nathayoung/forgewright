using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core.Appearance;
using WinUIMail.Services;

namespace WinUIMail.Views;

// Filling the drop-downs with their choices and the saved values, and the small buttons on list rows. Used by every section.
public sealed partial class SettingsPage
{
    /// <summary>Shows the saved choices. Called once from the constructor.</summary>
    private void ShowSavedChoices()
    {
        Bind(PreviewLinesCombo, AppSettings.PreviewLineChoices, n => n switch { 0 => "None", 1 => "1 line", _ => $"{n} lines" },
            _settings.PreviewLines, v => _settings.PreviewLines = v);
        Bind(SenderPicturesCombo, [0, 1, 2], n => (SenderPictures)n switch
        {
            SenderPictures.Colored => "A color for each person",
            SenderPictures.Plain => "Gray",
            _ => "None",
        }, (int)_settings.SenderPictures, v => _settings.SenderPictures = (SenderPictures)v);
        Bind(StartPageCombo, [0, 1, 2, 3, 4], n => ((StartPage)n).ToString(), (int)_settings.StartPage, v => _settings.StartPage = (StartPage)v);
        Bind(AfterRemovingCombo, [0, 1, 2], n => (AfterRemoving)n switch
        {
            AfterRemoving.Next => "Open the next message",
            AfterRemoving.Previous => "Open the previous message",
            _ => "Go back to the list",
        }, (int)_settings.AfterRemoving, v => _settings.AfterRemoving = (AfterRemoving)v);
        Bind(ReadingWidthCombo, [0, 1], n => n == 0 ? "Fit the window" : "Comfortable width",
            _settings.ReadingComfortableWidth ? 1 : 0, v => _settings.ReadingComfortableWidth = v == 1);
        Bind(UndoBarCombo, AppSettings.UndoBarChoices, n => n == 0 ? "Don't show it" : $"{n} seconds",
            _settings.UndoBarSeconds, v => _settings.UndoBarSeconds = v);
        Bind(QuietFromCombo, AppSettings.QuietTimeChoices, TimeText, _settings.QuietFrom, v => _settings.QuietFrom = v);
        Bind(QuietUntilCombo, AppSettings.QuietTimeChoices, TimeText, _settings.QuietUntil, v => _settings.QuietUntil = v);
        AttachmentReminderSwitch.IsOn = _settings.AttachmentReminder;
        QuietHoursSwitch.IsOn = _settings.QuietHoursOn;
        QuietWeekendsSwitch.IsOn = _settings.QuietWeekends;
        EnableListCards();
        EnableQuietCards();
    }

    private static string TimeText(int minutes) => DateTime.Today.AddMinutes(minutes).ToShortTimeString();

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
}
