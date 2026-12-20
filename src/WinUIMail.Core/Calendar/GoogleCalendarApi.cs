using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinUIMail.Core.Accounts;

namespace WinUIMail.Core.Calendar;

/// <summary>Calendars of Gmail and Google Workspace accounts, through the Google Calendar API.</summary>
public sealed partial class GoogleCalendarApi(HttpClient? http = null) : CalendarApiBase(http), ICalendarApi
{
    public const string BaseUrl = "https://www.googleapis.com/calendar/v3";

    public AuthMethod Method => AuthMethod.Google;
    protected override string ProviderName => "Google";

    public async Task<IReadOnlyList<CalendarInfo>> GetCalendarsAsync(string accessToken, CancellationToken ct = default)
    {
        var list = new List<CalendarInfo>();
        string? pageToken = null;
        do
        {
            var url = $"{BaseUrl}/users/me/calendarList?maxResults=250" +
                (pageToken is null ? "" : $"&pageToken={Uri.EscapeDataString(pageToken)}");
            var page = await GetJsonAsync(url, accessToken, ct).ConfigureAwait(false);
            foreach (var c in Items(page, "items"))
            {
                // Calendars the user hid in Google Calendar's list stay hidden here too.
                if (Bool(c, "hidden") || Bool(c, "deleted")) continue;
                list.Add(new CalendarInfo
                {
                    RemoteId = Str(c, "id")!,
                    Name = NullIfBlank(Str(c, "summaryOverride")) ?? Str(c, "summary") ?? "Calendar",
                    Color = NullIfBlank(Str(c, "backgroundColor")),
                    IsDefault = Bool(c, "primary"),
                    CanEdit = Str(c, "accessRole") is "owner" or "writer",
                });
            }
            pageToken = Str(page, "nextPageToken");
        } while (pageToken is not null);
        return list;
    }

    public async Task<IReadOnlyList<CalendarEvent>> GetEventsAsync(string accessToken, string calendarRemoteId,
        CalendarWindow window, CancellationToken ct = default)
    {
        var list = new List<CalendarEvent>();
        string? pageToken = null;
        do
        {
            var url = $"{BaseUrl}/calendars/{Uri.EscapeDataString(calendarRemoteId)}/events" +
                "?singleEvents=true&orderBy=startTime&maxResults=2500" +
                $"&timeMin={Uri.EscapeDataString(window.StartUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture))}" +
                $"&timeMax={Uri.EscapeDataString(window.EndUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture))}" +
                (pageToken is null ? "" : $"&pageToken={Uri.EscapeDataString(pageToken)}");
            var page = await GetJsonAsync(url, accessToken, ct).ConfigureAwait(false);
            // "Use the calendar's default reminder" events need the calendar's defaults, which come with each page.
            var defaults = PopupMinutes(Items(page, "defaultReminders"));
            foreach (var e in Items(page, "items"))
                if (ReadEvent(e, defaults) is { } ev) list.Add(ev);
            pageToken = Str(page, "nextPageToken");
        } while (pageToken is not null);
        return list;
    }

    private string EventsUrl(string calendarRemoteId) => $"{BaseUrl}/calendars/{Uri.EscapeDataString(calendarRemoteId)}/events";

    public async Task<CalendarEvent> CreateEventAsync(string accessToken, string calendarRemoteId, EventDraft draft,
        CancellationToken ct = default)
    {
        var json = await SendJsonAsync(HttpMethod.Post, EventsUrl(calendarRemoteId), accessToken, Body(draft), ct)
            .ConfigureAwait(false);
        return ReadEvent(json) ?? throw new HttpRequestException("Google didn't return the new event.");
    }

    public async Task<CalendarEvent> UpdateEventAsync(string accessToken, string calendarRemoteId, string eventRemoteId,
        EventDraft draft, CancellationToken ct = default)
    {
        // sendUpdates=all tells guests about the change, like Google Calendar's "Send" choice.
        var json = await SendJsonAsync(HttpMethod.Patch,
            $"{EventsUrl(calendarRemoteId)}/{Uri.EscapeDataString(eventRemoteId)}?sendUpdates=all",
            accessToken, Body(draft), ct).ConfigureAwait(false);
        return ReadEvent(json) ?? throw new HttpRequestException("Google didn't return the changed event.");
    }

    public Task DeleteEventAsync(string accessToken, string calendarRemoteId, string eventRemoteId, CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Delete, $"{EventsUrl(calendarRemoteId)}/{Uri.EscapeDataString(eventRemoteId)}?sendUpdates=all",
            accessToken, null, ct);

    /// <summary>
    /// Google has no "accept" call: the user's own entry in the guest list gets the new answer, and
    /// the whole guest list is sent back (Google replaces the list as a unit).
    /// </summary>
    public async Task RespondAsync(string accessToken, string calendarRemoteId, string eventRemoteId, EventResponse response,
        CancellationToken ct = default)
    {
        var status = response switch
        {
            EventResponse.Accepted => "accepted",
            EventResponse.Tentative => "tentative",
            EventResponse.Declined => "declined",
            _ => throw new ArgumentOutOfRangeException(nameof(response), "Answer with Accepted, Tentative or Declined."),
        };
        var url = $"{EventsUrl(calendarRemoteId)}/{Uri.EscapeDataString(eventRemoteId)}";
        var current = await GetJsonAsync(url, accessToken, ct).ConfigureAwait(false);

        var found = false;
        var attendees = new List<Dictionary<string, object?>>();
        foreach (var a in Items(current, "attendees"))
        {
            var copy = JsonSerializer.Deserialize<Dictionary<string, object?>>(a.GetRawText())!;
            if (Bool(a, "self"))
            {
                copy["responseStatus"] = status;
                found = true;
            }
            attendees.Add(copy);
        }
        if (!found)
            throw new InvalidOperationException("You aren't on this event's guest list, so there's nothing to answer.");

        await SendJsonAsync(HttpMethod.Patch, url + "?sendUpdates=all", accessToken,
            new Dictionary<string, object?> { ["attendees"] = attendees }, ct).ConfigureAwait(false);
    }

    /// <summary>Google wants a "date" for all-day events (end = the day after) and a "dateTime" plus IANA zone otherwise.</summary>
    internal static Dictionary<string, object?> Body(EventDraft d)
    {
        Dictionary<string, object?> start, end;
        if (d.IsAllDay)
        {
            start = new() { ["date"] = d.StartDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };
            end = new() { ["date"] = d.LastDate.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };
        }
        else
        {
            const string format = "yyyy-MM-dd'T'HH:mm:ss'Z'";
            start = new()
            {
                ["dateTime"] = d.StartUtc.UtcDateTime.ToString(format, CultureInfo.InvariantCulture),
                ["timeZone"] = d.IanaTimeZone,
            };
            end = new()
            {
                ["dateTime"] = d.EndUtc.UtcDateTime.ToString(format, CultureInfo.InvariantCulture),
                ["timeZone"] = d.IanaTimeZone,
            };
        }
        return new Dictionary<string, object?>
        {
            ["summary"] = d.Title,
            ["location"] = d.Location ?? "",
            ["description"] = d.Description ?? "",
            ["start"] = start,
            ["end"] = end,
            ["reminders"] = new Dictionary<string, object?>
            {
                ["useDefault"] = false,
                ["overrides"] = d.ReminderMinutes is { } minutes
                    ? new object[] { new Dictionary<string, object?> { ["method"] = "popup", ["minutes"] = minutes } }
                    : Array.Empty<object>(),
            },
        };
    }

    // defaultReminder: the calendar's default reminder, for events that use it.
    internal static CalendarEvent? ReadEvent(JsonElement e, int? defaultReminder = null)
    {
        var id = Str(e, "id");
        // Cancelled occurrences and "working location" markers aren't events to show.
        if (id is null || Str(e, "status") == "cancelled" || Str(e, "eventType") == "workingLocation") return null;

        var start = ReadTime(Obj(e, "start"), out var allDay);
        var end = ReadTime(Obj(e, "end"), out _);
        if (start is null) return null;
        end ??= allDay ? start.Value.AddDays(1) : start.Value;

        var organizer = Obj(e, "organizer");
        var me = Items(e, "attendees").FirstOrDefault(a => Bool(a, "self"));
        var response = Bool(organizer, "self")
            ? EventResponse.Organizer
            : Str(me, "responseStatus") switch
            {
                "accepted" => EventResponse.Accepted,
                "tentative" => EventResponse.Tentative,
                "declined" => EventResponse.Declined,
                "needsAction" => EventResponse.NotResponded,
                _ => EventResponse.None,
            };

        var video = Items(Obj(e, "conferenceData"), "entryPoints")
            .FirstOrDefault(p => Str(p, "entryPointType") == "video");

        return new CalendarEvent
        {
            RemoteId = id,
            Title = Str(e, "summary") ?? "",
            Location = NullIfBlank(Str(e, "location")),
            Description = NullIfBlank(HtmlToText(Str(e, "description"))),
            StartUtc = start.Value,
            EndUtc = end.Value < start.Value ? start.Value : end.Value,
            IsAllDay = allDay,
            OrganizerName = NullIfBlank(Str(organizer, "displayName")),
            OrganizerEmail = NullIfBlank(Str(organizer, "email")),
            MyResponse = response,
            ShowAs = Str(e, "eventType") == "outOfOffice" ? EventShowAs.OutOfOffice
                : Str(e, "transparency") == "transparent" ? EventShowAs.Free
                : response == EventResponse.Tentative ? EventShowAs.Tentative
                : EventShowAs.Busy,
            SeriesId = NullIfBlank(Str(e, "recurringEventId")),
            OnlineMeetingUrl = NullIfBlank(Str(video, "uri")) ?? NullIfBlank(Str(e, "hangoutLink")),
            WebLink = NullIfBlank(Str(e, "htmlLink")),
            ETag = Str(e, "etag"),
            ReminderMinutes = Obj(e, "reminders") is { ValueKind: JsonValueKind.Object } r
                ? (Bool(r, "useDefault") ? defaultReminder : PopupMinutes(Items(r, "overrides")))
                : defaultReminder,
        };
    }

    /// <summary>The soonest pop-up reminder among Google's reminders (email reminders don't show on the PC).</summary>
    private static int? PopupMinutes(IEnumerable<JsonElement> reminders)
    {
        int? best = null;
        foreach (var r in reminders)
        {
            if (Str(r, "method") != "popup" || !r.TryGetProperty("minutes", out var m) || m.ValueKind != JsonValueKind.Number)
                continue;
            var minutes = m.GetInt32();
            if (best is null || minutes < best) best = minutes;
        }
        return best;
    }

    /// <summary>Google gives all-day events a "date" (yyyy-MM-dd) and timed ones a "dateTime" with an offset.</summary>
    internal static DateTimeOffset? ReadTime(JsonElement t, out bool allDay)
    {
        allDay = false;
        if (Str(t, "dateTime") is { } dt &&
            DateTimeOffset.TryParse(dt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when))
            return when.ToUniversalTime();
        if (Str(t, "date") is { } d &&
            DateOnly.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            allDay = true;
            return new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        }
        return null;
    }

    /// <summary>Google event notes can contain simple HTML (links, line breaks, bold). Moth shows plain text.</summary>
    internal static string? HtmlToText(string? html)
    {
        if (string.IsNullOrEmpty(html) || !html.Contains('<')) return html is null ? null : WebUtility.HtmlDecode(html);
        var text = LineBreaks().Replace(html, "\n");
        text = Tags().Replace(text, "");
        return WebUtility.HtmlDecode(text).Trim();
    }

    [GeneratedRegex(@"<br\s*/?>|</p>|</div>|</li>", RegexOptions.IgnoreCase)] private static partial Regex LineBreaks();
    [GeneratedRegex(@"<[^>]+>")] private static partial Regex Tags();
}
