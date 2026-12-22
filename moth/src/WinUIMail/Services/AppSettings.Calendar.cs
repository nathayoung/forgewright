using WinUIMail.Core.Calendar;

namespace WinUIMail.Services;

// Settings > Calendar, and the calendar view Moth remembers.
public sealed partial class AppSettings
{
    public static IReadOnlyList<int> CalendarSyncChoices { get; } = [0, 5, 10, 15, 30, 60];

    /// <summary>Minutes between calendar checks; 0 = only when Refresh is pressed. 10 unless changed.</summary>
    public int CalendarSyncMinutes
    {
        get => Choice("CalendarSyncMinutes", CalendarSyncChoices, 10);
        set { if (SetChoice("CalendarSyncMinutes", CalendarSyncChoices, 10, value)) CalendarCheckingChanged?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>Raised after <see cref="CalendarSyncMinutes"/> changes.</summary>
    public event EventHandler? CalendarCheckingChanged;

    public static IReadOnlyList<int> EventLengthChoices { get; } = [15, 30, 45, 60, 90, 120];

    /// <summary>How long a new calendar event lasts at first. 60 minutes unless changed.</summary>
    public int EventLengthMinutes
    {
        get => Choice("EventLengthMinutes", EventLengthChoices, 60);
        set => SetChoice("EventLengthMinutes", EventLengthChoices, 60, value);
    }

    public static IReadOnlyList<int> EventStartChoices { get; } = [6, 7, 8, 9, 10, 11, 12, 13];

    /// <summary>Hour a new event starts at when made on a day other than today. 9 (AM) unless changed.</summary>
    public int EventStartHour
    {
        get => Choice("EventStartHour", EventStartChoices, 9);
        set => SetChoice("EventStartHour", EventStartChoices, 9, value);
    }

    private const string MatchCalendarColorsKey = "MatchCalendarColors";

    /// <summary>Raised after <see cref="MatchCalendarColors"/> changes.</summary>
    public event EventHandler? MatchCalendarColorsChanged;

    /// <summary>Whether an account's main calendar is drawn in the account's color. On unless turned off.</summary>
    public bool MatchCalendarColors
    {
        get => _values[MatchCalendarColorsKey] is not bool b || b;
        set
        {
            if (value == MatchCalendarColors) return;
            _values[MatchCalendarColorsKey] = value;
            MatchCalendarColorsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private const string CalendarRemindersKey = "CalendarReminders";

    /// <summary>Whether event reminders show as Windows notifications. On unless turned off.</summary>
    public bool CalendarReminders
    {
        get => _values[CalendarRemindersKey] is not bool b || b;
        set => _values[CalendarRemindersKey] = value;
    }

    private const string CalendarViewKey = "CalendarView";

    /// <summary>The calendar view last picked (month, week or agenda). The page shows a smaller one when it doesn't fit.</summary>
    public CalendarViewMode CalendarView
    {
        get => _values[CalendarViewKey] is int i && Enum.IsDefined((CalendarViewMode)i) ? (CalendarViewMode)i : CalendarViewMode.Month;
        set => _values[CalendarViewKey] = (int)value;
    }
}
