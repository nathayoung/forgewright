using System.Net;
using WinUIMail.Core.Calendar;

namespace WinUIMail.Core.Tests.Calendar;

public class GraphCalendarApiTests
{
    private static readonly CalendarWindow Window =
        new(DateTimeOffset.Parse("2026-09-01T00:00Z"), DateTimeOffset.Parse("2028-01-01T00:00Z"));

    [Fact]
    public async Task Reads_calendars_across_pages()
    {
        var web = new FakeWebApi(uri => uri.Query.Contains("page2")
            ? (HttpStatusCode.OK, new { value = new object[] { new { id = "c2", name = "Birthdays", hexColor = "", color = "lightGreen", canEdit = false } } })
            : (HttpStatusCode.OK, new Dictionary<string, object>
            {
                ["value"] = new object[] { new { id = "c1", name = "Calendar", hexColor = "#0078d4", isDefaultCalendar = true, canEdit = true } },
                ["@odata.nextLink"] = GraphCalendarApi.BaseUrl + "/me/calendars?page2",
            }));
        var api = new GraphCalendarApi(new HttpClient(web));

        var calendars = await api.GetCalendarsAsync("tok");

        Assert.Equal(2, calendars.Count);
        Assert.True(calendars[0].IsDefault);
        Assert.Equal("#0078d4", calendars[0].Color);
        Assert.Equal("#6BB700", calendars[1].Color);
        Assert.False(calendars[1].CanEdit);
        Assert.Equal("Bearer tok", web.Requests[0].Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task Reads_events_in_the_window_in_UTC()
    {
        var web = new FakeWebApi(_ => (HttpStatusCode.OK, new
        {
            value = new object[]
            {
                new
                {
                    id = "e1", subject = "Standup", isAllDay = false,
                    start = new { dateTime = "2026-12-21T15:00:00.0000000", timeZone = "UTC" },
                    end = new { dateTime = "2026-12-21T15:15:00.0000000", timeZone = "UTC" },
                    location = new { displayName = "Room 1" },
                    body = new { contentType = "text", content = "Agenda" },
                    organizer = new { emailAddress = new { name = "Boss", address = "boss@contoso.com" } },
                    responseStatus = new { response = "tentativelyAccepted" },
                    showAs = "tentative", seriesMasterId = "series-1",
                    onlineMeeting = new { joinUrl = "https://teams.example/join" },
                    webLink = "https://outlook.live.com/e1", changeKey = "ck1",
                },
                new
                {
                    id = "e2", subject = "Holiday", isAllDay = true,
                    start = new { dateTime = "2026-12-25T00:00:00.0000000", timeZone = "UTC" },
                    end = new { dateTime = "2026-12-26T00:00:00.0000000", timeZone = "UTC" },
                    responseStatus = new { response = "organizer" }, showAs = "oof",
                },
            },
        }));
        var api = new GraphCalendarApi(new HttpClient(web));

        var events = await api.GetEventsAsync("tok", "cal/1", Window);

        var url = web.Requests[0].RequestUri!.ToString();
        Assert.Contains("/me/calendars/cal%2F1/calendarView", url);
        Assert.Contains("startDateTime=2026-09-01T00%3A00%3A00", url);
        Assert.Contains("outlook.timezone=\"UTC\"", web.Requests[0].Headers.GetValues("Prefer"));

        var standup = events[0];
        Assert.Equal(DateTimeOffset.Parse("2026-12-21T15:00Z"), standup.StartUtc);
        Assert.Equal(DateTimeOffset.Parse("2026-12-21T15:15Z"), standup.EndUtc);
        Assert.Equal("Room 1", standup.Location);
        Assert.Equal("Agenda", standup.Description);
        Assert.Equal("boss@contoso.com", standup.OrganizerEmail);
        Assert.Equal(EventResponse.Tentative, standup.MyResponse);
        Assert.Equal(EventShowAs.Tentative, standup.ShowAs);
        Assert.True(standup.IsRecurring);
        Assert.Equal("https://teams.example/join", standup.OnlineMeetingUrl);

        var holiday = events[1];
        Assert.True(holiday.IsAllDay);
        Assert.Equal(new DateOnly(2026, 12, 25), holiday.StartDate);
        Assert.Equal(new DateOnly(2026, 12, 25), holiday.LastDate);
        Assert.Equal(EventResponse.Organizer, holiday.MyResponse);
        Assert.Equal(EventShowAs.OutOfOffice, holiday.ShowAs);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Refused_access_asks_to_connect(HttpStatusCode status)
    {
        var web = new FakeWebApi(_ => (status, new { error = new { code = "ErrorAccessDenied", message = "Access is denied." } }));
        var ex = await Assert.ThrowsAsync<CalendarAccessRequiredException>(() =>
            new GraphCalendarApi(new HttpClient(web)).GetCalendarsAsync("tok"));
        Assert.Contains("Access is denied.", ex.Message);
    }

    [Fact]
    public async Task Server_errors_are_http_errors()
    {
        var web = new FakeWebApi(_ => (HttpStatusCode.ServiceUnavailable, new { error = new { message = "Try later" } }));
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            new GraphCalendarApi(new HttpClient(web)).GetCalendarsAsync("tok"));
        Assert.Contains("503", ex.Message);
    }
}

public class GoogleCalendarApiTests
{
    private static readonly CalendarWindow Window =
        new(DateTimeOffset.Parse("2026-09-01T00:00Z"), DateTimeOffset.Parse("2028-01-01T00:00Z"));

    [Fact]
    public async Task Reads_calendars_and_skips_hidden_ones()
    {
        var web = new FakeWebApi(_ => (HttpStatusCode.OK, new
        {
            items = new object[]
            {
                new { id = "me@gmail.com", summary = "Me", backgroundColor = "#9fe1e7", primary = true, accessRole = "owner" },
                new { id = "holidays", summary = "Holidays", summaryOverride = "US holidays", accessRole = "reader" },
                new { id = "old", summary = "Old", accessRole = "owner", hidden = true },
            },
        }));
        var calendars = await new GoogleCalendarApi(new HttpClient(web)).GetCalendarsAsync("tok");

        Assert.Equal(["Me", "US holidays"], calendars.Select(c => c.Name));
        Assert.True(calendars[0].IsDefault && calendars[0].CanEdit);
        Assert.False(calendars[1].CanEdit);
        Assert.Equal("#9fe1e7", calendars[0].Color);
    }

    [Fact]
    public async Task Reads_events_across_pages_with_repeats_expanded()
    {
        var web = new FakeWebApi(uri => uri.Query.Contains("pageToken=p2")
            ? (HttpStatusCode.OK, new
            {
                items = new object[]
                {
                    new { id = "x", status = "cancelled" },
                    new { id = "wl", eventType = "workingLocation", start = new { date = "2026-12-21" }, end = new { date = "2026-12-22" } },
                    new
                    {
                        id = "trip", summary = "Trip", start = new { date = "2026-12-24" }, end = new { date = "2026-12-27" },
                        transparency = "transparent",
                    },
                },
            })
            : (HttpStatusCode.OK, new
            {
                nextPageToken = "p2",
                items = new object[]
                {
                    new
                    {
                        id = "w_20261221", summary = "Gym", recurringEventId = "w",
                        start = new { dateTime = "2026-12-21T07:00:00-05:00" }, end = new { dateTime = "2026-12-21T08:00:00-05:00" },
                        description = "Bring <b>shoes</b><br>and water &amp; towel",
                        organizer = new { email = "friend@gmail.com", displayName = "Friend" },
                        attendees = new object[] { new { email = "me@gmail.com", self = true, responseStatus = "needsAction" } },
                        conferenceData = new { entryPoints = new object[] { new { entryPointType = "video", uri = "https://meet.google.com/abc" } } },
                        htmlLink = "https://calendar.google.com/e", etag = "\"1\"",
                    },
                },
            }));
        var api = new GoogleCalendarApi(new HttpClient(web));

        var events = await api.GetEventsAsync("tok", "me@gmail.com", Window);

        var first = web.Requests[0].RequestUri!.ToString();
        Assert.Contains("/calendars/me%40gmail.com/events", first);
        Assert.Contains("singleEvents=true", first);
        Assert.Contains("timeMin=2026-09-01T00%3A00%3A00Z", first);
        Assert.Contains("pageToken=p2", web.Requests[1].RequestUri!.ToString());

        Assert.Equal(["w_20261221", "trip"], events.Select(e => e.RemoteId));
        var gym = events[0];
        Assert.Equal(DateTimeOffset.Parse("2026-12-21T12:00Z"), gym.StartUtc);
        Assert.Equal("Bring shoes\nand water & towel", gym.Description);
        Assert.Equal(EventResponse.NotResponded, gym.MyResponse);
        Assert.Equal("https://meet.google.com/abc", gym.OnlineMeetingUrl);
        Assert.Equal("w", gym.SeriesId);

        var trip = events[1];
        Assert.True(trip.IsAllDay);
        Assert.Equal(new DateOnly(2026, 12, 24), trip.StartDate);
        Assert.Equal(new DateOnly(2026, 12, 26), trip.LastDate);
        Assert.Equal(EventShowAs.Free, trip.ShowAs);
    }
}
