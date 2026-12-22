using Microsoft.UI.Xaml;
using WinUIMail.Core.Appearance;
using WinUIMail.Services;

namespace WinUIMail.Views;

// The settings of AppSettings.Everyday.cs: how the list looks, what opens next, Undo, the attachment reminder,
// quiet hours and the start page.
public sealed partial class SettingsPage
{
    /// <summary>Shows the saved choices. Called once from the constructor.</summary>
    private void ShowEverydaySettings()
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

    /// <summary>The compact list has no pictures or preview.</summary>
    private void EnableListCards() =>
        PreviewLinesCard.IsEnabled = _settings.ListDensity == MessageListDensity.Comfortable;

    private void EnableQuietCards() =>
        QuietFromCard.IsEnabled = QuietUntilCard.IsEnabled = QuietWeekendsCard.IsEnabled = _settings.QuietHoursOn;

    private void AttachmentReminderSwitch_Toggled(object sender, RoutedEventArgs e) =>
        _settings.AttachmentReminder = AttachmentReminderSwitch.IsOn;

    private void QuietHoursSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        _settings.QuietHoursOn = QuietHoursSwitch.IsOn;
        EnableQuietCards();
        _ = ShowGlanceAsync();
    }

    private void QuietWeekendsSwitch_Toggled(object sender, RoutedEventArgs e) =>
        _settings.QuietWeekends = QuietWeekendsSwitch.IsOn;
}
