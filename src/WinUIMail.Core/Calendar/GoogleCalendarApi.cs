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
            foreach (var e in Items(page, "items"))
                if (ReadEvent(e) is { } ev) list.Add(ev);
            pageToken = Str(page, "nextPageToken");
        } while (pageToken is not null);
        return list;
    }

    internal static CalendarEvent? ReadEvent(JsonElement e)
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
        };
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
