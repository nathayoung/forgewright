using System.Globalization;

namespace WinUIMail.Core.Calendar;

/// <summary>The ways the calendar page can show events.</summary>
public enum CalendarViewMode
{
    /// <summary>Six weeks of day cells.</summary>
    Month = 0,

    /// <summary>Seven day columns with every event as a card.</summary>
    Week = 1,

    /// <summary>A list of the month's days that have events.</summary>
    Agenda = 2,
}

/// <summary>
/// Size rules for the calendar page: which views fit the space there is, and how many event
/// lines a month cell has room for. Sizes are in view pixels.
/// </summary>
public static class CalendarLayout
{
    /// <summary>
    /// Narrowest a month day column can be and still show readable event names; thinner than
    /// this, the agenda (or week) is more useful than a grid of cut-off chips.
    /// </summary>
    public const double MinMonthColumnWidth = 80;

    /// <summary>Lowest a month week row can be: room for the day number and a row of event dots.</summary>
    public const double MinMonthRowHeight = 34;

    /// <summary>Narrowest a week view day column can be and still show event titles.</summary>
    public const double MinWeekColumnWidth = 84;

    /// <summary>Lowest the week view can be: day headers plus one event card.</summary>
    public const double MinWeekHeight = 140;

    /// <summary>Below this page width the selected day's panel opens over the calendar instead of beside it.</summary>
    public const double SidePanelInlineWidth = 900;

    // Month cell parts (kept in step with the page's drawing).
    public const double DayNumberHeight = 22;
    public const double ChipHeight = 18;
    public const double ChipSpacing = 2;
    public const double MoreLineHeight = 16;
    public const double CellChrome = 2 + 8; // 1 px border and 4 px padding, top and bottom

    /// <summary>Most event lines a month cell shows, however tall it is.</summary>
    public const int MaxLines = 8;

    public static bool MonthFits(double width, double height) =>
        width >= 7 * MinMonthColumnWidth && height >= 6 * MinMonthRowHeight;

    public static bool WeekFits(double width, double height) =>
        width >= 7 * MinWeekColumnWidth && height >= MinWeekHeight;

    public static bool Fits(CalendarViewMode view, double width, double height) => view switch
    {
        CalendarViewMode.Month => MonthFits(width, height),
        CalendarViewMode.Week => WeekFits(width, height),
        _ => true,
    };

    /// <summary>
    /// The view to show: the chosen one when it fits, else the next smaller one that does
    /// (month, then week, then the agenda list, which always fits).
    /// </summary>
    public static CalendarViewMode Effective(CalendarViewMode chosen, double width, double height)
    {
        if (width <= 0 || height <= 0) return chosen; // not measured yet
        if (chosen == CalendarViewMode.Month && !MonthFits(width, height))
            chosen = CalendarViewMode.Week;
        if (chosen == CalendarViewMode.Week && !WeekFits(width, height))
            chosen = CalendarViewMode.Agenda;
        return chosen;
    }

    /// <summary>
    /// How many event lines (chips or multi-day bars) a month cell of this height can list, with
    /// room left for a "+N more" line. Zero means only coloured dots fit next to the day number.
    /// </summary>
    public static int LinesThatFit(double cellHeight)
    {
        var room = cellHeight - CellChrome - DayNumberHeight - MoreLineHeight;
        if (room < ChipHeight + ChipSpacing) return 0;
        return Math.Min(MaxLines, (int)Math.Floor(room / (ChipHeight + ChipSpacing)));
    }

    /// <summary>The first day of the week that holds <paramref name="day"/>.</summary>
    public static DateOnly WeekStart(DateOnly day, DayOfWeek firstDayOfWeek) =>
        day.AddDays(-(((int)day.DayOfWeek - (int)firstDayOfWeek + 7) % 7));

    /// <summary>
    /// "December 14 – 20, 2026", or "Dec 28, 2026 – Jan 3, 2027" across a year end.
    /// Short (for narrow windows): "Dec 14 – 20" or "Dec 28 – Jan 3", without the year.
    /// </summary>
    public static string WeekTitle(DateOnly start, CultureInfo culture, bool brief = false)
    {
        var end = start.AddDays(6);
        if (brief)
            return start.Month == end.Month
                ? $"{start.ToString("MMM d", culture)} – {end.Day}"
                : $"{start.ToString("MMM d", culture)} – {end.ToString("MMM d", culture)}";
        if (start.Year != end.Year)
            return $"{start.ToString("MMM d, yyyy", culture)} – {end.ToString("MMM d, yyyy", culture)}";
        if (start.Month != end.Month)
            return $"{start.ToString("MMM d", culture)} – {end.ToString("MMM d", culture)}, {end.Year}";
        return $"{start.ToString("MMMM d", culture)} – {end.Day}, {end.Year}";
    }

    /// <summary>"December 2026", or "Dec 2026" when brief.</summary>
    public static string MonthTitle(DateOnly month, CultureInfo culture, bool brief = false) =>
        brief ? month.ToString("MMM yyyy", culture) : month.ToString("Y", culture);
}
