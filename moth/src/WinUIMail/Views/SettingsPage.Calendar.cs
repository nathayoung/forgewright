using WinUIMail.Services;

namespace WinUIMail.Views;

// Settings > Calendar.
public sealed partial class SettingsPage
{
    /// <summary>Shows the saved Calendar settings. Called once from the constructor.</summary>
    private void ShowCalendarSettings()
    {
        static string Minutes(int m) => m == 0 ? "Only when I press Refresh" : m == 60 ? "Every hour" : $"Every {m} minutes";
        static string Length(int m) => m < 60 ? $"{m} minutes" : m == 60 ? "1 hour" : m % 60 == 0 ? $"{m / 60} hours" : $"{m / 60.0:0.#} hours";

        Bind(CalendarSyncCombo, AppSettings.CalendarSyncChoices, Minutes, _settings.CalendarSyncMinutes, v => _settings.CalendarSyncMinutes = v);
        Bind(EventLengthCombo, AppSettings.EventLengthChoices, Length, _settings.EventLengthMinutes, v => _settings.EventLengthMinutes = v);
        Bind(EventStartCombo, AppSettings.EventStartChoices, Hour, _settings.EventStartHour, v => _settings.EventStartHour = v);
    }
}
