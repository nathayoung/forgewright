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
        "onlineMeeting,webLink,changeKey,isCancelled";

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
            var page = await GetJsonAsync(url, accessToken, ct,
                ("Prefer", "outlook.timezone=\"UTC\""),
                ("Prefer", "outlook.body-content-type=\"text\"")).ConfigureAwait(false);
            foreach (var e in Items(page, "value"))
                if (ReadEvent(e) is { } ev) list.Add(ev);
            url = Str(page, "@odata.nextLink");
        }
        return list;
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
