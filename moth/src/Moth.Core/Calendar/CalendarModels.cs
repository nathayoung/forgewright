namespace Moth.Core.Calendar;

/// <summary>One calendar in an account, such as "Calendar", "Birthdays" or a shared family calendar.</summary>
public sealed record CalendarInfo
{
    /// <summary>Local database ID (0 until saved).</summary>
    public long Id { get; init; }
    public Guid AccountId { get; init; }

    /// <summary>The calendar's ID at Microsoft or Google.</summary>
    public required string RemoteId { get; init; }
    public required string Name { get; init; }

    /// <summary>The color the provider shows it in, as #RRGGBB, or null if it has none.</summary>
    public string? Color { get; init; }

    /// <summary>The color the user picked in Moth (#RRGGBB), or null to use <see cref="Color"/>. Stays on this PC.</summary>
    public string? CustomColor { get; init; }

    /// <summary>The color to draw the calendar in.</summary>
    public string? DisplayColor => CustomColor ?? Color;

    /// <summary>The account's main calendar.</summary>
    public bool IsDefault { get; init; }

    /// <summary>False for calendars the user can only read (holidays, someone else's shared calendar).</summary>
    public bool CanEdit { get; init; }

    /// <summary>Whether Moth shows this calendar's events (the checkbox next to it).</summary>
    public bool IsVisible { get; init; } = true;

    public DateTimeOffset? LastSyncedUtc { get; init; }
}

/// <summary>How the user answered an invitation.</summary>
public enum EventResponse
{
    None = 0,
    /// <summary>The user created the event.</summary>
    Organizer = 1,
    Accepted = 2,
    Tentative = 3,
    Declined = 4,
    /// <summary>Invited, not answered yet.</summary>
    NotResponded = 5,
}

/// <summary>How the event shows on the user's free/busy schedule.</summary>
public enum EventShowAs
{
    Busy = 0,
    Free = 1,
    Tentative = 2,
    OutOfOffice = 3,
    WorkingElsewhere = 4,
}

/// <summary>
/// One event, or one occurrence of a repeating event (repeating events are stored as their
/// individual occurrences, the way both Microsoft and Google hand them out).
/// </summary>
public sealed record CalendarEvent
{
    /// <summary>Local database ID (0 until saved).</summary>
    public long Id { get; init; }

    /// <summary>Local ID of the calendar it belongs to (0 until saved).</summary>
    public long CalendarId { get; init; }

    /// <summary>The event's ID at Microsoft or Google.</summary>
    public required string RemoteId { get; init; }

    public string Title { get; init; } = "";
    public string? Location { get; init; }

    /// <summary>The event's notes, as plain text.</summary>
    public string? Description { get; init; }

    /// <summary>
    /// When it starts. For all-day events this is midnight UTC of the first day; use
    /// <see cref="StartDate"/> instead, because an all-day event covers the same calendar day in every time zone.
    /// </summary>
    public DateTimeOffset StartUtc { get; init; }

    /// <summary>When it ends. For all-day events, midnight UTC of the day after the last day.</summary>
    public DateTimeOffset EndUtc { get; init; }

    public bool IsAllDay { get; init; }

    public string? OrganizerName { get; init; }
    public string? OrganizerEmail { get; init; }
    public EventResponse MyResponse { get; init; }
    public EventShowAs ShowAs { get; init; }

    /// <summary>For an occurrence of a repeating event: the ID of the series it belongs to.</summary>
    public string? SeriesId { get; init; }

    /// <summary>Teams, Meet or Skype link, if the event has one.</summary>
    public string? OnlineMeetingUrl { get; init; }

    /// <summary>Opens the event on outlook.com or calendar.google.com.</summary>
    public string? WebLink { get; init; }

    /// <summary>The provider's version tag, used later to avoid overwriting someone else's change.</summary>
    public string? ETag { get; init; }

    /// <summary>Minutes before the start to remind the user, or null for no reminder.</summary>
    public int? ReminderMinutes { get; init; }

    public bool IsRecurring => SeriesId is not null;

    /// <summary>First day of an all-day event.</summary>
    public DateOnly StartDate => DateOnly.FromDateTime(StartUtc.UtcDateTime);

    /// <summary>Last day of an all-day event (inclusive).</summary>
    public DateOnly LastDate => DateOnly.FromDateTime(EndUtc.UtcDateTime.AddTicks(-1));
}

/// <summary>The stretch of time Moth keeps on the PC: from a few months back to a year ahead.</summary>
public sealed record CalendarWindow(DateTimeOffset StartUtc, DateTimeOffset EndUtc)
{
    /// <summary>Months before the current month that are kept.</summary>
    public const int MonthsBack = 3;

    /// <summary>Months after the current month that are kept.</summary>
    public const int MonthsAhead = 12;

    /// <summary>The window around <paramref name="now"/>: the first of the month 3 months back to 13 months ahead.</summary>
    public static CalendarWindow Around(DateTimeOffset now)
    {
        var month = new DateTimeOffset(now.UtcDateTime.Year, now.UtcDateTime.Month, 1, 0, 0, 0, TimeSpan.Zero);
        return new CalendarWindow(month.AddMonths(-MonthsBack), month.AddMonths(MonthsAhead + 1));
    }
}

/// <summary>
/// What the user typed in the event editor. For timed events <see cref="Start"/> and <see cref="End"/>
/// are wall-clock times in <see cref="TimeZone"/>; for all-day events only their dates count, and
/// <see cref="End"/> is the last day (inclusive).
/// </summary>
public sealed record EventDraft
{
    public string Title { get; init; } = "";
    public string? Location { get; init; }
    public string? Description { get; init; }
    public bool IsAllDay { get; init; }

    /// <summary>Minutes before the start to remind the user, or null for no reminder.</summary>
    public int? ReminderMinutes { get; init; } = 15;

    public DateTime Start { get; init; }
    public DateTime End { get; init; }

    /// <summary>The zone the times were entered in (the PC's zone by default).</summary>
    public TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.Local;

    public DateOnly StartDate => DateOnly.FromDateTime(Start);
    public DateOnly LastDate => DateOnly.FromDateTime(End) < StartDate ? StartDate : DateOnly.FromDateTime(End);

    /// <summary>Start as an instant (timed events).</summary>
    public DateTimeOffset StartUtc => ToUtc(Start);

    /// <summary>End as an instant (timed events); never before the start.</summary>
    public DateTimeOffset EndUtc => ToUtc(End) < StartUtc ? StartUtc : ToUtc(End);

    private DateTimeOffset ToUtc(DateTime local)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        while (TimeZone.IsInvalidTime(local)) local = local.AddMinutes(30);
        return new DateTimeOffset(local, TimeZone.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>The zone's IANA name (like "America/Chicago"), which Google wants.</summary>
    public string IanaTimeZone => TimeZone.HasIanaId
        ? TimeZone.Id
        : TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZone.Id, out var iana) ? iana : "UTC";

    /// <summary>The zone's Windows name (like "Central Standard Time"), which Microsoft Graph prefers.</summary>
    public string WindowsTimeZone => !TimeZone.HasIanaId
        ? TimeZone.Id
        : TimeZoneInfo.TryConvertIanaIdToWindowsId(TimeZone.Id, out var win) ? win : "UTC";

    /// <summary>Trims the text fields and gives untitled events a name, the way Outlook and Google do.</summary>
    public EventDraft Cleaned() => this with
    {
        Title = string.IsNullOrWhiteSpace(Title) ? "(No title)" : Title.Trim(),
        Location = string.IsNullOrWhiteSpace(Location) ? null : Location.Trim(),
        Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(),
    };

    /// <summary>A new event as it will look in the calendar, to show before the server has made it.</summary>
    public CalendarEvent ToNewEvent(long calendarId) =>
        ApplyTo(new CalendarEvent { RemoteId = "", CalendarId = calendarId, MyResponse = EventResponse.Organizer });

    /// <summary><paramref name="e"/> as it will look with this draft saved.</summary>
    public CalendarEvent ApplyTo(CalendarEvent e)
    {
        var d = Cleaned();
        return e with
        {
            Title = d.Title, Location = d.Location, Description = d.Description, IsAllDay = d.IsAllDay, ReminderMinutes = d.ReminderMinutes,
            StartUtc = d.IsAllDay ? new DateTimeOffset(d.StartDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : d.StartUtc,
            EndUtc = d.IsAllDay ? new DateTimeOffset(d.LastDate.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : d.EndUtc,
        };
    }

    /// <summary>A draft filled in from an existing event, for editing.</summary>
    public static EventDraft From(CalendarEvent e, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        return e.IsAllDay
            ? new EventDraft
            {
                Title = e.Title, Location = e.Location, Description = e.Description, IsAllDay = true, TimeZone = zone,
                ReminderMinutes = e.ReminderMinutes,
                Start = e.StartDate.ToDateTime(TimeOnly.MinValue), End = e.LastDate.ToDateTime(TimeOnly.MinValue),
            }
            : new EventDraft
            {
                Title = e.Title, Location = e.Location, Description = e.Description, TimeZone = zone,
                ReminderMinutes = e.ReminderMinutes,
                Start = TimeZoneInfo.ConvertTime(e.StartUtc, zone).DateTime,
                End = TimeZoneInfo.ConvertTime(e.EndUtc, zone).DateTime,
            };
    }
}
