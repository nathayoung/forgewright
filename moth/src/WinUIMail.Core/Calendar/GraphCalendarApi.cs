using System.Globalization;
using System.Text.Json;
using WinUIMail.Core.Accounts;

namespace WinUIMail.Core.Calendar;

/// <summary>Calendars of Outlook.com, Hotmail, MSN, Live and Microsoft 365 accounts, through Microsoft Graph.</summary>
public sealed class GraphCalendarApi(HttpClient? http = null) : CalendarApiBase(http), ICalendarApi
{
    public const string BaseUrl = "https://graph.microsoft.com/v1.0";

    private const string EventFields =
        "id,subject,location,body,start,end,isAllDay,organizer,responseStatus,showAs,seriesMasterId," +
        "onlineMeeting,webLink,changeKey,isCancelled,isReminderOn,reminderMinutesBeforeStart";

    public AuthMethod Method => AuthMethod.Microsoft;
    protected override string ProviderName => "Microsoft";

    public async Task<IReadOnlyList<CalendarInfo>> GetCalendarsAsync(string accessToken, CancellationToken ct = default)
    {
        var list = new List<CalendarInfo>();
        string? url = $"{BaseUrl}/me/calendars?$top=100&$select=id,name,hexColor,color,isDefaultCalendar,canEdit";
        while (url is not null)
        {
            var page = await GetJsonAsync(url, accessToken, ct).ConfigureAwait(false);
            foreach (var c in Items(page, "value"))
            {
                list.Add(new CalendarInfo
                {
                    RemoteId = Str(c, "id")!,
                    Name = Str(c, "name") ?? "Calendar",
                    Color = NullIfBlank(Str(c, "hexColor")) ?? NamedColor(Str(c, "color")),
                    IsDefault = Bool(c, "isDefaultCalendar"),
                    CanEdit = Bool(c, "canEdit"),
                });
            }
            url = Str(page, "@odata.nextLink");
        }
        return list;
    }

    public async Task<IReadOnlyList<CalendarEvent>> GetEventsAsync(string accessToken, string calendarRemoteId,
        CalendarWindow window, CancellationToken ct = default)
    {
        var list = new List<CalendarEvent>();
        string? url = $"{BaseUrl}/me/calendars/{Uri.EscapeDataString(calendarRemoteId)}/calendarView" +
            $"?startDateTime={Uri.EscapeDataString(window.StartUtc.UtcDateTime.ToString("o", CultureInfo.InvariantCulture))}" +
            $"&endDateTime={Uri.EscapeDataString(window.EndUtc.UtcDateTime.ToString("o", CultureInfo.InvariantCulture))}" +
            $"&$top=250&$select={EventFields}";
        while (url is not null)
        {
            var page = await GetJsonAsync(url, accessToken, ct, UtcTimes).ConfigureAwait(false);
            foreach (var e in Items(page, "value"))
                if (ReadEvent(e) is { } ev) list.Add(ev);
            url = Str(page, "@odata.nextLink");
        }
        return list;
    }

    private static readonly (string, string)[] UtcTimes = [("Prefer", "outlook.timezone=\"UTC\""), ("Prefer", "outlook.body-content-type=\"text\"")];

    public async Task<CalendarEvent> CreateEventAsync(string accessToken, string calendarRemoteId, EventDraft draft,
        CancellationToken ct = default)
    {
        var json = await SendJsonAsync(HttpMethod.Post, $"{BaseUrl}/me/calendars/{Uri.EscapeDataString(calendarRemoteId)}/events",
            accessToken, Body(draft), ct, UtcTimes).ConfigureAwait(false);
        return ReadEvent(json) ?? throw new HttpRequestException("Microsoft didn't return the new event.");
    }

    public async Task<CalendarEvent> UpdateEventAsync(string accessToken, string calendarRemoteId, string eventRemoteId,
        EventDraft draft, CancellationToken ct = default)
    {
        var json = await SendJsonAsync(HttpMethod.Patch, $"{BaseUrl}/me/events/{Uri.EscapeDataString(eventRemoteId)}",
            accessToken, Body(draft), ct, UtcTimes).ConfigureAwait(false);
        return ReadEvent(json) ?? throw new HttpRequestException("Microsoft didn't return the changed event.");
    }

    public Task DeleteEventAsync(string accessToken, string calendarRemoteId, string eventRemoteId, CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Delete, $"{BaseUrl}/me/events/{Uri.EscapeDataString(eventRemoteId)}", accessToken, null, ct);

    public Task RespondAsync(string accessToken, string calendarRemoteId, string eventRemoteId, EventResponse response,
        CancellationToken ct = default)
    {
        var action = response switch
        {
            EventResponse.Accepted => "accept",
            EventResponse.Tentative => "tentativelyAccept",
            EventResponse.Declined => "decline",
            _ => throw new ArgumentOutOfRangeException(nameof(response), "Answer with Accepted, Tentative or Declined."),
        };
        return SendJsonAsync(HttpMethod.Post, $"{BaseUrl}/me/events/{Uri.EscapeDataString(eventRemoteId)}/{action}",
            accessToken, new Dictionary<string, object> { ["sendResponse"] = true }, ct);
    }

    /// <summary>
    /// Graph wants wall-clock times plus a Windows time zone name. All-day events run from midnight
    /// of the first day to midnight after the last day.
    /// </summary>
    internal static Dictionary<string, object?> Body(EventDraft d)
    {
        const string format = "yyyy-MM-dd'T'HH:mm:ss";
        var zone = d.WindowsTimeZone;
        (string Start, string End) times = d.IsAllDay
            ? (d.StartDate.ToDateTime(TimeOnly.MinValue).ToString(format, CultureInfo.InvariantCulture),
               d.LastDate.AddDays(1).ToDateTime(TimeOnly.MinValue).ToString(format, CultureInfo.InvariantCulture))
            : (d.Start.ToString(format, CultureInfo.InvariantCulture),
               (d.End < d.Start ? d.Start : d.End).ToString(format, CultureInfo.InvariantCulture));
        return new Dictionary<string, object?>
        {
            ["subject"] = d.Title,
            ["body"] = new Dictionary<string, object?> { ["contentType"] = "text", ["content"] = d.Description ?? "" },
            ["location"] = new Dictionary<string, object?> { ["displayName"] = d.Location ?? "" },
            ["isAllDay"] = d.IsAllDay,
            ["isReminderOn"] = d.ReminderMinutes is not null,
            ["reminderMinutesBeforeStart"] = d.ReminderMinutes ?? 0,
            ["start"] = new Dictionary<string, object?> { ["dateTime"] = times.Start, ["timeZone"] = zone },
            ["end"] = new Dictionary<string, object?> { ["dateTime"] = times.End, ["timeZone"] = zone },
        };
    }

    internal static CalendarEvent? ReadEvent(JsonElement e)
    {
        var id = Str(e, "id");
        if (id is null) return null;
        var allDay = Bool(e, "isAllDay");
        var start = ReadTime(Obj(e, "start"), allDay);
        var end = ReadTime(Obj(e, "end"), allDay);
        if (start is null || end is null) return null;

        var organizer = Obj(Obj(e, "organizer"), "emailAddress");
        return new CalendarEvent
        {
            RemoteId = id,
            Title = Str(e, "subject") ?? "",
            Location = NullIfBlank(Str(Obj(e, "location"), "displayName")),
            Description = NullIfBlank(Str(Obj(e, "body"), "content")),
            StartUtc = start.Value,
            EndUtc = end.Value < start.Value ? start.Value : end.Value,
            IsAllDay = allDay,
            OrganizerName = NullIfBlank(Str(organizer, "name")),
            OrganizerEmail = NullIfBlank(Str(organizer, "address")),
            MyResponse = Str(Obj(e, "responseStatus"), "response") switch
            {
                "organizer" => EventResponse.Organizer,
                "accepted" => EventResponse.Accepted,
                "tentativelyAccepted" => EventResponse.Tentative,
                "declined" => EventResponse.Declined,
                "notResponded" => EventResponse.NotResponded,
                _ => EventResponse.None,
            },
            ShowAs = Str(e, "showAs") switch
            {
                "free" => EventShowAs.Free,
                "tentative" => EventShowAs.Tentative,
                "oof" => EventShowAs.OutOfOffice,
                "workingElsewhere" => EventShowAs.WorkingElsewhere,
                _ => EventShowAs.Busy,
            },
            SeriesId = NullIfBlank(Str(e, "seriesMasterId")),
            OnlineMeetingUrl = NullIfBlank(Str(Obj(e, "onlineMeeting"), "joinUrl")),
            WebLink = NullIfBlank(Str(e, "webLink")),
            ETag = Str(e, "changeKey"),
            ReminderMinutes = Bool(e, "isReminderOn") && e.TryGetProperty("reminderMinutesBeforeStart", out var m) &&
                              m.ValueKind == JsonValueKind.Number ? m.GetInt32() : null,
        };
    }

    /// <summary>
    /// Graph gives times as a local date-time plus a time zone name. Moth asks for UTC, but reads
    /// other zones too. All-day events keep just the date, as UTC midnight.
    /// </summary>
    internal static DateTimeOffset? ReadTime(JsonElement t, bool allDay)
    {
        if (!DateTime.TryParse(Str(t, "dateTime"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return null;
        if (allDay) return new DateTimeOffset(local.Date, TimeSpan.Zero);

        var zoneName = Str(t, "timeZone");
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zoneName is null or "UTC" or "Etc/UTC" or "Coordinated Universal Time")
            return new DateTimeOffset(local, TimeSpan.Zero);
        try
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneName);
            return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return new DateTimeOffset(local, TimeSpan.Zero);
        }
    }

    /// <summary>Outlook's preset calendar colors, for calendars that have no hex color.</summary>
    private static string? NamedColor(string? name) => name switch
    {
        "lightBlue" => "#71AFE5",
        "lightGreen" => "#6BB700",
        "lightOrange" => "#F7A85B",
        "lightGray" => "#A6A6A6",
        "lightYellow" => "#F2D600",
        "lightTeal" => "#00B7C3",
        "lightPink" => "#E87DAE",
        "lightBrown" => "#BB9167",
        "lightRed" => "#E74856",
        _ => null,
    };
}
