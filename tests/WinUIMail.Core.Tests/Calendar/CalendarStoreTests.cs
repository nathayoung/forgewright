using WinUIMail.Core.Calendar;

namespace WinUIMail.Core.Tests.Calendar;

public class CalendarStoreTests
{
    private static readonly Guid Account = Guid.NewGuid();

    private static CalendarInfo Cal(string id, string name = "Calendar", bool isDefault = false) =>
        new() { RemoteId = id, Name = name, IsDefault = isDefault, CanEdit = true, Color = "#336699" };

    [Fact]
    public async Task ReplaceCalendars_adds_updates_and_removes_but_keeps_ids_and_visibility()
    {
        await using var t = await TempCalendarStore.CreateAsync();
        var first = await t.Store.ReplaceCalendarsAsync(Account, [Cal("a", "Work"), Cal("b", "Home", isDefault: true)]);
        Assert.Equal(["Home", "Work"], first.Select(c => c.Name)); // default first
        var work = first.Single(c => c.RemoteId == "a");
        await t.Store.SetCalendarVisibleAsync(work.Id, false);

        var second = await t.Store.ReplaceCalendarsAsync(Account, [Cal("a", "Work renamed"), Cal("c", "New")]);

        Assert.Equal(["New", "Work renamed"], second.Select(c => c.Name).Order());
        var workAgain = second.Single(c => c.RemoteId == "a");
        Assert.Equal(work.Id, workAgain.Id);
        Assert.False(workAgain.IsVisible);
        Assert.Equal(Account, workAgain.AccountId);
    }

    [Fact]
    public async Task ReplaceEvents_mirrors_the_download_and_stamps_the_calendar()
    {
        await using var t = await TempCalendarStore.CreateAsync();
        var cal = (await t.Store.ReplaceCalendarsAsync(Account, [Cal("a")])).Single();
        var synced = DateTimeOffset.Parse("2026-12-20T10:00:00Z");

        await t.Store.ReplaceEventsAsync(cal.Id,
            [Ev.At("1", "2026-12-21T09:00", "2026-12-21T10:00", "Dentist"), Ev.At("2", "2026-12-22T09:00", "2026-12-22T10:00")], synced);
        var dentist = (await t.Store.GetEventsAsync(synced, synced.AddDays(7))).Single(e => e.RemoteId == "1");

        await t.Store.ReplaceEventsAsync(cal.Id,
            [Ev.At("1", "2026-12-21T11:00", "2026-12-21T12:00", "Dentist (moved)") with { Location = "Main St" }], synced);

        var events = await t.Store.GetEventsAsync(synced, synced.AddDays(7));
        var moved = Assert.Single(events);
        Assert.Equal(dentist.Id, moved.Id);
        Assert.Equal("Dentist (moved)", moved.Title);
        Assert.Equal("Main St", moved.Location);
        Assert.Equal(DateTimeOffset.Parse("2026-12-21T11:00:00Z"), moved.StartUtc);
        Assert.Equal(synced, (await t.Store.GetCalendarsAsync(Account)).Single().LastSyncedUtc);
    }

    [Fact]
    public async Task GetEvents_finds_overlaps_and_skips_hidden_calendars()
    {
        await using var t = await TempCalendarStore.CreateAsync();
        var cals = await t.Store.ReplaceCalendarsAsync(Account, [Cal("shown"), Cal("hidden")]);
        var shown = cals.Single(c => c.RemoteId == "shown");
        var hidden = cals.Single(c => c.RemoteId == "hidden");
        var now = DateTimeOffset.UtcNow;
        await t.Store.ReplaceEventsAsync(shown.Id,
        [
            Ev.At("before", "2026-12-20T08:00", "2026-12-20T09:00"),
            Ev.At("across", "2026-12-20T23:00", "2026-12-21T01:00"),
            Ev.At("inside", "2026-12-21T12:00", "2026-12-21T13:00"),
            Ev.At("after", "2026-12-22T00:00", "2026-12-22T01:00"),
            Ev.AllDay("holiday", "2026-12-21"),
        ], now);
        await t.Store.ReplaceEventsAsync(hidden.Id, [Ev.At("secret", "2026-12-21T12:00", "2026-12-21T13:00")], now);
        await t.Store.SetCalendarVisibleAsync(hidden.Id, false);

        var day = await t.Store.GetEventsAsync(DateTimeOffset.Parse("2026-12-21T00:00Z"), DateTimeOffset.Parse("2026-12-22T00:00Z"));

        Assert.Equal(["holiday", "across", "inside"], day.Select(e => e.RemoteId));
        var all = await t.Store.GetEventsAsync(DateTimeOffset.Parse("2026-12-21T00:00Z"), DateTimeOffset.Parse("2026-12-22T00:00Z"),
            visibleOnly: false);
        Assert.Contains(all, e => e.RemoteId == "secret");
    }

    [Fact]
    public async Task Removing_a_calendar_or_account_deletes_its_events()
    {
        await using var t = await TempCalendarStore.CreateAsync();
        var cal = (await t.Store.ReplaceCalendarsAsync(Account, [Cal("a")])).Single();
        await t.Store.ReplaceEventsAsync(cal.Id, [Ev.At("1", "2026-12-21T09:00", "2026-12-21T10:00")], DateTimeOffset.UtcNow);
        var range = (DateTimeOffset.Parse("2026-12-01T00:00Z"), DateTimeOffset.Parse("2027-01-01T00:00Z"));

        await t.Store.DeleteAccountAsync(Account);

        Assert.Empty(await t.Store.GetCalendarsAsync());
        Assert.Empty(await t.Store.GetEventsAsync(range.Item1, range.Item2, visibleOnly: false));
    }
}
