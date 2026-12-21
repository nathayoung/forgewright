using System.Net;
using Microsoft.Extensions.Time.Testing;
using WinUIMail.Core.Calendar;

namespace WinUIMail.Core.Tests.Calendar;

public class CalendarRemindersTests
{
    private static readonly Guid Account = Guid.NewGuid();

    private static async Task<(TempCalendarStore Temp, CalendarInfo Cal)> StoreWithAsync(params CalendarEvent[] events)
    {
        var temp = await TempCalendarStore.CreateAsync();
        var cal = (await temp.Store.ReplaceCalendarsAsync(Account, [new CalendarInfo { RemoteId = "c", Name = "C" }])).Single();
        await temp.Store.ReplaceEventsAsync(cal.Id, events, DateTimeOffset.UtcNow);
        return (temp, cal);
    }

    [Fact]
    public async Task Each_reminder_fires_once_when_its_time_comes()
    {
        var (temp, _) = await StoreWithAsync(
            Ev.At("standup", "2026-12-21T09:00", "2026-12-21T09:15", "Standup") with { ReminderMinutes = 10 },
            Ev.At("silent", "2026-12-21T09:00", "2026-12-21T09:15") with { ReminderMinutes = null },
            Ev.At("declined", "2026-12-21T09:00", "2026-12-21T09:15") with { ReminderMinutes = 10, MyResponse = EventResponse.Declined });
        await using var _t = temp;
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-21T08:40Z"));
        var reminders = new CalendarReminders(temp.Store, clock, TimeZoneInfo.Utc);

        Assert.Empty(await reminders.GetDueAsync());
        clock.Advance(TimeSpan.FromMinutes(10)); // 08:50 = 10 minutes before
        var due = Assert.Single(await reminders.GetDueAsync());
        Assert.Equal("Standup", due.Event.Title);
        Assert.Equal(DateTimeOffset.Parse("2026-12-21T09:00Z"), due.StartsAt);
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Empty(await reminders.GetDueAsync());
    }

    [Fact]
    public async Task A_snoozed_reminder_comes_back_once_unless_the_event_is_gone()
    {
        var (temp, cal) = await StoreWithAsync(
            Ev.At("standup", "2026-12-21T09:00", "2026-12-21T09:15", "Standup") with { ReminderMinutes = 10 });
        await using var _t = temp;
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-21T08:50Z"));
        var reminders = new CalendarReminders(temp.Store, clock, TimeZoneInfo.Utc);
        var due = Assert.Single(await reminders.GetDueAsync());

        reminders.Snooze(due.Event.Id, due.StartsAt, clock.GetUtcNow().AddMinutes(5));
        clock.Advance(TimeSpan.FromMinutes(4));
        Assert.Empty(await reminders.GetDueAsync());
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal("Standup", Assert.Single(await reminders.GetDueAsync()).Event.Title);
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Empty(await reminders.GetDueAsync());

        reminders.Snooze(due.Event.Id, due.StartsAt, due.StartsAt);
        await temp.Store.ReplaceEventsAsync(cal.Id, [], DateTimeOffset.UtcNow);
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Empty(await reminders.GetDueAsync());
    }

    [Fact]
    public async Task Old_reminders_from_while_Moth_was_closed_are_skipped_but_recent_ones_show()
    {
        var (temp, _) = await StoreWithAsync(
            Ev.At("long-ago", "2026-12-21T08:00", "2026-12-21T09:00") with { ReminderMinutes = 15 },
            Ev.At("just-now", "2026-12-21T09:10", "2026-12-21T09:30") with { ReminderMinutes = 15 });
        await using var _t = temp;
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-21T08:57Z"));

        var due = await new CalendarReminders(temp.Store, clock, TimeZoneInfo.Utc).GetDueAsync();

        Assert.Equal(["just-now"], due.Select(d => d.Event.RemoteId));
    }

    [Fact]
    public async Task All_day_reminders_count_from_local_midnight()
    {
        var plus9 = TimeZoneInfo.CreateCustomTimeZone("UTC+9", TimeSpan.FromHours(9), "UTC+9", "UTC+9");
        var (temp, _) = await StoreWithAsync(Ev.AllDay("trip", "2026-12-24") with { ReminderMinutes = 60 });
        await using var _t = temp;
        // Local midnight of Dec 24 in UTC+9 is 15:00 UTC on Dec 23; an hour before is 14:00 UTC.
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-23T13:59Z"));
        var reminders = new CalendarReminders(temp.Store, clock, plus9);

        Assert.Empty(await reminders.GetDueAsync());
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Single(await reminders.GetDueAsync());
    }
}

public class CalendarReminderParsingTests
{
    [Fact]
    public void Graph_reads_the_reminder_only_when_it_is_on()
    {
        var on = System.Text.Json.JsonDocument.Parse("""
            {"id":"a","isAllDay":false,"isReminderOn":true,"reminderMinutesBeforeStart":15,
             "start":{"dateTime":"2026-12-21T09:00:00","timeZone":"UTC"},"end":{"dateTime":"2026-12-21T10:00:00","timeZone":"UTC"}}
            """).RootElement;
        var off = System.Text.Json.JsonDocument.Parse(on.GetRawText().Replace("\"isReminderOn\":true", "\"isReminderOn\":false")).RootElement;
        Assert.Equal(15, GraphCalendarApi.ReadEvent(on)!.ReminderMinutes);
        Assert.Null(GraphCalendarApi.ReadEvent(off)!.ReminderMinutes);
    }

    [Fact]
    public async Task Google_uses_the_calendar_default_or_the_soonest_popup_override()
    {
        var web = new FakeWebApi(_ => (HttpStatusCode.OK, new
        {
            defaultReminders = new object[] { new { method = "popup", minutes = 30 } },
            items = new object[]
            {
                new { id = "default", start = new { date = "2026-12-24" }, end = new { date = "2026-12-25" }, reminders = new { useDefault = true } },
                new
                {
                    id = "custom", start = new { date = "2026-12-24" }, end = new { date = "2026-12-25" },
                    reminders = new
                    {
                        useDefault = false,
                        overrides = new object[] { new { method = "email", minutes = 5 }, new { method = "popup", minutes = 60 }, new { method = "popup", minutes = 10 } },
                    },
                },
                new { id = "none", start = new { date = "2026-12-24" }, end = new { date = "2026-12-25" }, reminders = new { useDefault = false } },
            },
        }));
        var window = new CalendarWindow(DateTimeOffset.Parse("2026-12-01T00:00Z"), DateTimeOffset.Parse("2027-01-01T00:00Z"));

        var events = await new GoogleCalendarApi(new HttpClient(web)).GetEventsAsync("tok", "primary", window);

        Assert.Equal([30, 10, null], events.Select(e => e.ReminderMinutes));
    }

    [Fact]
    public void Writing_sends_the_reminder_to_both_providers()
    {
        var draft = new EventDraft { Title = "x", ReminderMinutes = 10, Start = new DateTime(2026, 12, 21, 9, 0, 0), End = new DateTime(2026, 12, 21, 10, 0, 0) };
        var graph = GraphCalendarApi.Body(draft);
        Assert.Equal(true, graph["isReminderOn"]);
        Assert.Equal(10, graph["reminderMinutesBeforeStart"]);
        Assert.Equal(false, GraphCalendarApi.Body(draft with { ReminderMinutes = null })["isReminderOn"]);

        var google = System.Text.Json.JsonSerializer.SerializeToElement(GoogleCalendarApi.Body(draft));
        Assert.Equal(10, google.GetProperty("reminders").GetProperty("overrides")[0].GetProperty("minutes").GetInt32());
        Assert.False(google.GetProperty("reminders").GetProperty("useDefault").GetBoolean());
    }
}

public class CalendarColorTests
{
    [Fact]
    public async Task Own_color_wins_and_survives_a_sync()
    {
        await using var temp = await TempCalendarStore.CreateAsync();
        var account = Guid.NewGuid();
        var cal = (await temp.Store.ReplaceCalendarsAsync(account, [new CalendarInfo { RemoteId = "c", Name = "C", Color = "#111111" }])).Single();

        await temp.Store.SetCalendarColorAsync(cal.Id, "#D13438");
        var synced = (await temp.Store.ReplaceCalendarsAsync(account, [new CalendarInfo { RemoteId = "c", Name = "C", Color = "#222222" }])).Single();

        Assert.Equal("#222222", synced.Color);
        Assert.Equal("#D13438", synced.DisplayColor);
        await temp.Store.SetCalendarColorAsync(cal.Id, null);
        Assert.Equal("#222222", (await temp.Store.GetCalendarsAsync(account)).Single().DisplayColor);
    }
}
