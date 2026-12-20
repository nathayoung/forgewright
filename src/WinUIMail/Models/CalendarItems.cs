using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Calendar;

namespace WinUIMail.Models;

/// <summary>One event as the calendar page shows it: local times, color and display text.</summary>
public sealed class CalendarEventItem(CalendarEvent e, CalendarInfo? calendar, string accountEmail, Windows.UI.Color color)
{
    public CalendarEvent Event { get; } = e;

    public string Title { get; } = string.IsNullOrWhiteSpace(e.Title) ? "(No title)" : e.Title;

    public SolidColorBrush ColorBrush { get; } = new(color);

    /// <summary>The event color, faded, as a chip background in the month grid.</summary>
    public SolidColorBrush ChipBrush { get; } = new(Windows.UI.Color.FromArgb(0x40, color.R, color.G, color.B));

    public string CalendarName { get; } = calendar?.Name ?? "";
    public string AccountEmail { get; } = accountEmail;
    public string CalendarLabel => $"{CalendarName} · {AccountEmail}";

    public DateTime LocalStart => Event.StartUtc.ToLocalTime().DateTime;
    public DateTime LocalEnd => Event.EndUtc.ToLocalTime().DateTime;

    /// <summary>
    /// Covers more than one day (a vacation, a trip): the month grid draws it as one bar across
    /// the days instead of a chip in every day.
    /// </summary>
    public bool IsMultiDay => Event.IsAllDay
        ? Event.LastDate > Event.StartDate
        : LocalEnd > LocalStart && LocalEnd.AddTicks(-1).Date > LocalStart.Date;

    /// <summary>"All day", "9:00 AM – 10:00 AM", or a date range for multi-day events.</summary>
    public string TimeText
    {
        get
        {
            if (Event.IsAllDay)
                return Event.StartDate == Event.LastDate
                    ? "All day"
                    : $"{Event.StartDate.ToString("MMM d", CultureInfo.CurrentCulture)} – {Event.LastDate.ToString("MMM d", CultureInfo.CurrentCulture)}";
            return LocalStart.Date == LocalEnd.Date || LocalEnd == LocalStart.Date.AddDays(1)
                ? $"{LocalStart:t} – {LocalEnd:t}"
                : $"{LocalStart:MMM d, t} – {LocalEnd:MMM d, t}";
        }
    }

    /// <summary>Short time for the month grid: "9:00 AM", or nothing for all-day events.</summary>
    public string ShortTime => Event.IsAllDay ? "" : LocalStart.ToString("t", CultureInfo.CurrentCulture);

    /// <summary>Full date line for the details panel.</summary>
    public string DateText => Event.IsAllDay
        ? (Event.StartDate == Event.LastDate
            ? Event.StartDate.ToString("D", CultureInfo.CurrentCulture)
            : $"{Event.StartDate.ToString("D", CultureInfo.CurrentCulture)} – {Event.LastDate.ToString("D", CultureInfo.CurrentCulture)}")
        : LocalStart.ToString("D", CultureInfo.CurrentCulture);

    public string Location => Event.Location ?? "";
    public bool HasLocation => !string.IsNullOrEmpty(Event.Location);
    public string Description => Event.Description ?? "";
    public bool HasDescription => !string.IsNullOrEmpty(Event.Description);

    public string OrganizerText => Event.OrganizerName is { } n
        ? (Event.OrganizerEmail is { } m ? $"{n} <{m}>" : n)
        : Event.OrganizerEmail ?? "";
    public bool HasOrganizer => Event.MyResponse is not (EventResponse.Organizer or EventResponse.None) && OrganizerText.Length > 0;

    public string ResponseText => Event.MyResponse switch
    {
        EventResponse.Accepted => "You accepted",
        EventResponse.Tentative => "You answered maybe",
        EventResponse.Declined => "You declined",
        EventResponse.NotResponded => "You haven't answered yet",
        _ => "",
    };
    public bool HasResponse => ResponseText.Length > 0;

    public string RepeatText => Event.IsRecurring ? "Repeats" : "";

    public string ReminderText => Event.ReminderMinutes is { } m ? $"Reminder: {ReminderChoice.Describe(m)}" : "No reminder";
    public bool IsRecurring => Event.IsRecurring;

    public Uri? JoinUri => Uri.TryCreate(Event.OnlineMeetingUrl, UriKind.Absolute, out var u) && u.Scheme == "https" ? u : null;
    public bool HasJoinUri => JoinUri is not null;

    public Uri? WebUri => Uri.TryCreate(Event.WebLink, UriKind.Absolute, out var u) && u.Scheme == "https" ? u : null;
    public bool HasWebUri => WebUri is not null;
    public string WebLinkText => Event.WebLink?.Contains("google.com", StringComparison.OrdinalIgnoreCase) == true
        ? "Open in Google Calendar"
        : "Open in Outlook";

    /// <summary>The user can change or delete it: their own event in a calendar they can write to.</summary>
    public bool CanEdit { get; } = calendar?.CanEdit == true && e.MyResponse is EventResponse.Organizer or EventResponse.None;

    /// <summary>An invitation the user can answer.</summary>
    public bool CanRespond { get; } = calendar?.CanEdit == true &&
        e.MyResponse is EventResponse.NotResponded or EventResponse.Accepted or EventResponse.Tentative or EventResponse.Declined;

    /// <summary>Declined events are drawn faded.</summary>
    public double Opacity => Event.MyResponse == EventResponse.Declined ? 0.55 : 1.0;
}

/// <summary>One day cell of the month grid.</summary>
public sealed class CalendarDayItem(DateOnly date, bool inMonth, bool isToday, IReadOnlyList<CalendarEventItem> events)
{
    /// <summary>How many events a cell lists before "+N more".</summary>
    public const int MaxShown = 3;

    public DateOnly Date { get; } = date;
    public bool IsInMonth { get; } = inMonth;
    public bool IsToday { get; } = isToday;
    public IReadOnlyList<CalendarEventItem> Events { get; } = events;
}

/// <summary>A calendar's show/hide checkbox in the Calendars menu.</summary>
public sealed partial class CalendarToggleItem(CalendarInfo calendar, Windows.UI.Color color, Func<CalendarToggleItem, Task> onChanged)
    : ObservableObject
{
    public CalendarInfo Calendar { get; } = calendar;
    public string Name => Calendar.Name;
    public SolidColorBrush ColorBrush { get; } = new(color);

    [ObservableProperty]
    public partial bool? IsShown { get; set; } = calendar.IsVisible;

    partial void OnIsShownChanged(bool? value) => _ = onChanged(this);
}

/// <summary>An account in the calendar page: its sync state and its calendars.</summary>
public sealed class CalendarAccountItem(MailAccount account, CalendarAccountStatus status, IReadOnlyList<CalendarToggleItem> calendars)
{
    public MailAccount Account { get; } = account;
    public string Email => Account.EmailAddress;
    public CalendarAccountStatus Status { get; } = status;
    public IReadOnlyList<CalendarToggleItem> Calendars { get; } = calendars;

    public bool NeedsAccess => Status.Outcome == CalendarSyncOutcome.NeedsAccess;

    /// <summary>Shown as a bar above the month when something needs attention.</summary>
    public bool HasProblem => Status.Outcome is CalendarSyncOutcome.NeedsAccess or CalendarSyncOutcome.NeedsSignIn or CalendarSyncOutcome.Failed;

    public string ProblemTitle => Status.Outcome switch
    {
        CalendarSyncOutcome.NeedsAccess => $"Connect the calendar of {Email}",
        CalendarSyncOutcome.NeedsSignIn => $"Sign in to {Email} again",
        _ => $"Couldn't update the calendar of {Email}",
    };

    public string ProblemMessage => Status.Outcome == CalendarSyncOutcome.NeedsAccess
        ? "Moth needs your permission once to show this account's calendar."
        : Status.Message ?? "";

    public InfoBarSeverity Severity => NeedsAccess ? InfoBarSeverity.Informational : InfoBarSeverity.Warning;
}

/// <summary>A calendar the user can add events to, for the event editor's Calendar box.</summary>
public sealed record CalendarChoice(CalendarInfo Calendar, string AccountEmail)
{
    public string Label => $"{Calendar.Name} ({AccountEmail})";
}

/// <summary>A choice in the event editor's Reminder box.</summary>
public sealed record ReminderChoice(int? Minutes)
{
    public string Label => Minutes is { } m ? Describe(m) : "None";

    public static IReadOnlyList<ReminderChoice> Standard { get; } =
        [new((int?)null), new(0), new(5), new(10), new(15), new(30), new(60), new(120), new(1440), new(10080)];

    /// <summary>"15 minutes before", "1 day before", "At start".</summary>
    public static string Describe(int minutes) => minutes switch
    {
        0 => "At start",
        < 60 => $"{minutes} minute{(minutes == 1 ? "" : "s")} before",
        _ when minutes % 10080 == 0 => Plural(minutes / 10080, "week"),
        _ when minutes % 1440 == 0 => Plural(minutes / 1440, "day"),
        _ when minutes % 60 == 0 => Plural(minutes / 60, "hour"),
        _ => $"{minutes} minutes before",
    };

    private static string Plural(int n, string unit) => $"{n} {unit}{(n == 1 ? "" : "s")} before";
}
