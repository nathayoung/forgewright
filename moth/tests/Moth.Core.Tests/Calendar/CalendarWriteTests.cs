using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Moth.Core.Accounts;
using Moth.Core.Calendar;
using Moth.Core.Security;

namespace Moth.Core.Tests.Calendar;

public class CalendarWriteApiTests
{
    private static readonly TimeZoneInfo Chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");

    private static EventDraft Timed => new()
    {
        Title = "Dentist", Location = "Main St", Description = "Bring card", TimeZone = Chicago,
        Start = new DateTime(2026, 12, 21, 9, 0, 0), End = new DateTime(2026, 12, 21, 10, 30, 0),
    };

    private static EventDraft AllDay => new()
    {
        Title = "Trip", IsAllDay = true, TimeZone = Chicago,
        Start = new DateTime(2026, 12, 24), End = new DateTime(2026, 12, 26),
    };

    private static object GraphEvent(string id) => new
    {
        id, subject = "Dentist", isAllDay = false,
        start = new { dateTime = "2026-12-21T15:00:00.0000000", timeZone = "UTC" },
        end = new { dateTime = "2026-12-21T16:30:00.0000000", timeZone = "UTC" },
        responseStatus = new { response = "organizer" },
    };

    [Fact]
    public void Draft_converts_wall_clock_times_and_zone_names()
    {
        Assert.Equal(DateTimeOffset.Parse("2026-12-21T15:00Z"), Timed.StartUtc);
        Assert.Equal(DateTimeOffset.Parse("2026-12-21T16:30Z"), Timed.EndUtc);
        Assert.Equal("America/Chicago", Timed.IanaTimeZone);
        Assert.Equal("Central Standard Time", Timed.WindowsTimeZone);
        Assert.Equal(new DateOnly(2026, 12, 26), AllDay.LastDate);

        var back = EventDraft.From(Ev.At("1", "2026-12-21T15:00", "2026-12-21T16:30"), Chicago);
        Assert.Equal(new DateTime(2026, 12, 21, 9, 0, 0), back.Start);
        var backAllDay = EventDraft.From(Ev.AllDay("2", "2026-12-24", days: 3), Chicago);
        Assert.Equal((new DateTime(2026, 12, 24), new DateTime(2026, 12, 26)), (backAllDay.Start, backAllDay.End));
    }

    [Fact]
    public void Draft_shows_as_the_event_it_will_become()
    {
        var made = (Timed with { Title = "  Dentist ", Location = " " }).ToNewEvent(7);
        Assert.Equal(("Dentist", null, 7L, EventResponse.Organizer), (made.Title, made.Location, made.CalendarId, made.MyResponse));
        Assert.Equal((Timed.StartUtc, Timed.EndUtc), (made.StartUtc, made.EndUtc));

        var changed = AllDay.ApplyTo(made with { Id = 3, RemoteId = "r" });
        Assert.Equal((3L, "r", true), (changed.Id, changed.RemoteId, changed.IsAllDay));
        Assert.Equal((AllDay.StartDate, AllDay.LastDate), (changed.StartDate, changed.LastDate));
    }

    [Fact]
    public async Task Graph_create_sends_local_times_with_the_Windows_zone()
    {
        var web = FakeWebApi.ByRequest(_ => (HttpStatusCode.Created, GraphEvent("new1")));
        var created = await new GraphCalendarApi(new HttpClient(web)).CreateEventAsync("tok", "cal1", Timed);

        Assert.Equal(HttpMethod.Post, web.Requests[0].Method);
        Assert.EndsWith("/me/calendars/cal1/events", web.Requests[0].RequestUri!.AbsolutePath);
        var body = web.Bodies[0];
        Assert.Equal("Dentist", body.GetProperty("subject").GetString());
        Assert.Equal("2026-12-21T09:00:00", body.GetProperty("start").GetProperty("dateTime").GetString());
        Assert.Equal("Central Standard Time", body.GetProperty("start").GetProperty("timeZone").GetString());
        Assert.Equal("2026-12-21T10:30:00", body.GetProperty("end").GetProperty("dateTime").GetString());
        Assert.Equal("Bring card", body.GetProperty("body").GetProperty("content").GetString());
        Assert.Equal("new1", created.RemoteId);
        Assert.Equal(DateTimeOffset.Parse("2026-12-21T15:00Z"), created.StartUtc);
    }

    [Fact]
    public async Task Graph_all_day_event_runs_midnight_to_midnight_after_the_last_day()
    {
        var web = FakeWebApi.ByRequest(_ => (HttpStatusCode.OK, GraphEvent("e1")));
        await new GraphCalendarApi(new HttpClient(web)).UpdateEventAsync("tok", "cal1", "e/1", AllDay);

        Assert.Equal(HttpMethod.Patch, web.Requests[0].Method);
        Assert.EndsWith("/me/events/e%2F1", web.Requests[0].RequestUri!.AbsoluteUri);
        var body = web.Bodies[0];
        Assert.True(body.GetProperty("isAllDay").GetBoolean());
        Assert.Equal("2026-12-24T00:00:00", body.GetProperty("start").GetProperty("dateTime").GetString());
        Assert.Equal("2026-12-27T00:00:00", body.GetProperty("end").GetProperty("dateTime").GetString());
    }

    [Fact]
    public async Task Graph_delete_and_respond()
    {
        var web = FakeWebApi.ByRequest(r => r.Method == HttpMethod.Delete
            ? (HttpStatusCode.NotFound, new { error = new { message = "gone" } }) // already deleted is fine
            : (HttpStatusCode.Accepted, null));
        var api = new GraphCalendarApi(new HttpClient(web));

        await api.DeleteEventAsync("tok", "cal1", "e1");
        await api.RespondAsync("tok", "cal1", "e1", EventResponse.Tentative);

        Assert.Equal(HttpMethod.Delete, web.Requests[0].Method);
        Assert.EndsWith("/me/events/e1/tentativelyAccept", web.Requests[1].RequestUri!.AbsolutePath);
        Assert.True(web.Bodies[1].GetProperty("sendResponse").GetBoolean());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => api.RespondAsync("tok", "cal1", "e1", EventResponse.None));
    }

    [Fact]
    public async Task Google_create_sends_UTC_times_with_the_IANA_zone_and_dates_for_all_day()
    {
        var web = FakeWebApi.ByRequest(_ => (HttpStatusCode.OK, new
        {
            id = "g1", summary = "Trip", start = new { date = "2026-12-24" }, end = new { date = "2026-12-27" },
            organizer = new { self = true },
        }));
        var api = new GoogleCalendarApi(new HttpClient(web));

        await api.CreateEventAsync("tok", "me@gmail.com", Timed);
        var trip = await api.CreateEventAsync("tok", "me@gmail.com", AllDay);

        Assert.EndsWith("/calendars/me%40gmail.com/events", web.Requests[0].RequestUri!.AbsoluteUri);
        var timed = web.Bodies[0];
        Assert.Equal("2026-12-21T15:00:00Z", timed.GetProperty("start").GetProperty("dateTime").GetString());
        Assert.Equal("America/Chicago", timed.GetProperty("start").GetProperty("timeZone").GetString());
        Assert.Equal("Main St", timed.GetProperty("location").GetString());
        var allDay = web.Bodies[1];
        Assert.Equal("2026-12-24", allDay.GetProperty("start").GetProperty("date").GetString());
        Assert.Equal("2026-12-27", allDay.GetProperty("end").GetProperty("date").GetString());
        Assert.Equal(EventResponse.Organizer, trip.MyResponse);
    }

    [Fact]
    public async Task Google_respond_updates_only_the_users_own_guest_entry()
    {
        var web = FakeWebApi.ByRequest(r => r.Method == HttpMethod.Get
            ? (HttpStatusCode.OK, new
            {
                id = "g1",
                attendees = new object[]
                {
                    new { email = "boss@gmail.com", organizer = true, responseStatus = "accepted" },
                    new { email = "me@gmail.com", self = true, responseStatus = "needsAction" },
                },
            })
            : (HttpStatusCode.OK, new { id = "g1" }));

        await new GoogleCalendarApi(new HttpClient(web)).RespondAsync("tok", "primary", "g1", EventResponse.Declined);

        Assert.Equal(HttpMethod.Patch, web.Requests[1].Method);
        Assert.Contains("sendUpdates=all", web.Requests[1].RequestUri!.Query);
        var attendees = web.Bodies[1].GetProperty("attendees").EnumerateArray().ToList();
        Assert.Equal("accepted", attendees[0].GetProperty("responseStatus").GetString());
        Assert.Equal("declined", attendees[1].GetProperty("responseStatus").GetString());
        Assert.Equal("me@gmail.com", attendees[1].GetProperty("email").GetString());
    }

    [Fact]
    public async Task Google_respond_to_an_event_without_the_user_as_guest_fails_clearly()
    {
        var web = FakeWebApi.ByRequest(_ => (HttpStatusCode.OK, new { id = "g1" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new GoogleCalendarApi(new HttpClient(web)).RespondAsync("tok", "primary", "g1", EventResponse.Accepted));
        Assert.Single(web.Requests); // nothing was changed
    }
}

public class CalendarWriteServiceTests
{
    private static readonly MailAccount Outlook = TestAccounts.Create("me@outlook.com") with { Auth = AuthMethod.Microsoft };
    private static readonly MailAccount Other = TestAccounts.Create("other@outlook.com") with { Auth = AuthMethod.Microsoft };

    private static async Task<(TempCalendarStore Temp, CalendarService Service, FakeCalendarApi Api, CalendarInfo Mine, CalendarInfo ReadOnly)>
        SetUpAsync()
    {
        var temp = await TempCalendarStore.CreateAsync();
        var api = new FakeCalendarApi(AuthMethod.Microsoft);
        api.Calendars.Add(new CalendarInfo { RemoteId = "mine", Name = "Calendar", CanEdit = true, IsDefault = true });
        api.Calendars.Add(new CalendarInfo { RemoteId = "holidays", Name = "Holidays", CanEdit = false });
        api.Events["mine"] = [Ev.At("e1", "2026-12-21T09:00", "2026-12-21T10:00", "Standup") with { MyResponse = EventResponse.NotResponded }];
        var service = new CalendarService(temp.Store, new InMemoryCredentialStore(), [new FakeCalendarAccess(AuthMethod.Microsoft)],
            [api], new FakeTimeProvider(DateTimeOffset.Parse("2026-12-20T10:00Z")));
        await service.SyncAccountAsync(Outlook);
        var cals = await service.GetCalendarsAsync();
        return (temp, service, api, cals.Single(c => c.CanEdit), cals.Single(c => !c.CanEdit));
    }

    private static readonly DateOnly Day = new(2026, 12, 21);

    [Fact]
    public async Task Create_update_and_delete_go_to_the_server_then_the_local_copy()
    {
        var (temp, service, api, mine, _) = await SetUpAsync();
        await using var _t = temp;
        var draft = new EventDraft
        {
            Title = "  Lunch ", Location = " ", TimeZone = TimeZoneInfo.Utc,
            Start = new DateTime(2026, 12, 21, 12, 0, 0), End = new DateTime(2026, 12, 21, 13, 0, 0),
        };

        var created = await service.CreateEventAsync(Outlook, mine.Id, draft);
        Assert.Equal("Lunch", api.Drafts[^1].Title);
        Assert.Null(api.Drafts[^1].Location);
        Assert.Contains(await service.GetEventsAsync(Day, Day, TimeZoneInfo.Utc), e => e.Id == created.Id && e.Title == "Lunch");

        var moved = await service.UpdateEventAsync(Outlook, created, draft with { Title = "Late lunch", Start = draft.Start.AddHours(1), End = draft.End.AddHours(1) });
        Assert.Equal(created.Id, moved.Id);
        Assert.Equal(DateTimeOffset.Parse("2026-12-21T13:00Z"), moved.StartUtc);

        await service.DeleteEventAsync(Outlook, moved);
        Assert.DoesNotContain(await service.GetEventsAsync(Day, Day, TimeZoneInfo.Utc), e => e.Id == created.Id);
        Assert.Equal(["create mine", $"update mine {created.RemoteId}", $"delete mine {created.RemoteId}"], api.Calls);
    }

    [Fact]
    public async Task Respond_records_the_answer()
    {
        var (temp, service, api, _, _) = await SetUpAsync();
        await using var _t = temp;
        var standup = (await service.GetEventsAsync(Day, Day, TimeZoneInfo.Utc)).Single();

        await service.RespondAsync(Outlook, standup, EventResponse.Accepted);

        Assert.Equal("respond mine e1 Accepted", api.Calls.Single());
        Assert.Equal(EventResponse.Accepted, (await service.GetEventsAsync(Day, Day, TimeZoneInfo.Utc)).Single().MyResponse);
    }

    [Fact]
    public async Task Read_only_calendars_and_other_accounts_calendars_are_refused_before_calling_the_server()
    {
        var (temp, service, api, mine, readOnly) = await SetUpAsync();
        await using var _t = temp;
        var draft = new EventDraft { Title = "x", Start = new DateTime(2026, 12, 21, 9, 0, 0), End = new DateTime(2026, 12, 21, 10, 0, 0) };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateEventAsync(Outlook, readOnly.Id, draft));
        Assert.Contains("Holidays", ex.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateEventAsync(Other, mine.Id, draft));
        Assert.Empty(api.Calls);
    }

    [Fact]
    public async Task A_refused_change_leaves_the_local_copy_alone()
    {
        var (temp, service, api, _, _) = await SetUpAsync();
        await using var _t = temp;
        var standup = (await service.GetEventsAsync(Day, Day, TimeZoneInfo.Utc)).Single();
        api.ThrowOnWrite = new HttpRequestException("offline");

        await Assert.ThrowsAsync<HttpRequestException>(() => service.DeleteEventAsync(Outlook, standup));

        Assert.Single(await service.GetEventsAsync(Day, Day, TimeZoneInfo.Utc));
    }
}
