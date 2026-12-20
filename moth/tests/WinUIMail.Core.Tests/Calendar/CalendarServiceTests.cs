using Microsoft.Extensions.Time.Testing;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Calendar;
using WinUIMail.Core.Security;

namespace WinUIMail.Core.Tests.Calendar;

public class CalendarServiceTests
{
    private static readonly MailAccount Outlook = TestAccounts.Create("me@outlook.com") with { Auth = AuthMethod.Microsoft };
    private static readonly MailAccount Gmail = TestAccounts.Create("me@gmail.com") with { Auth = AuthMethod.Google };
    private static readonly MailAccount Imap = TestAccounts.Create("me@example.com");

    private sealed class Rig : IAsyncDisposable
    {
        public required TempCalendarStore Temp { get; init; }
        public FakeCalendarAccess MsAccess { get; } = new(AuthMethod.Microsoft);
        public FakeCalendarAccess GoogleAccess { get; } = new(AuthMethod.Google);
        public FakeCalendarApi MsApi { get; } = new(AuthMethod.Microsoft);
        public FakeCalendarApi GoogleApi { get; } = new(AuthMethod.Google);
        public InMemoryCredentialStore Credentials { get; } = new();
        public FakeTimeProvider Clock { get; } = new(DateTimeOffset.Parse("2026-12-20T10:00Z"));
        public CalendarService Service => field ??= new CalendarService(Temp.Store, Credentials,
            [MsAccess, GoogleAccess], [MsApi, GoogleApi], Clock);

        public static async Task<Rig> CreateAsync() => new() { Temp = await TempCalendarStore.CreateAsync() };
        public ValueTask DisposeAsync() => Temp.DisposeAsync();
    }

    [Fact]
    public async Task Sync_downloads_calendars_and_events_for_each_account()
    {
        await using var rig = await Rig.CreateAsync();
        rig.MsApi.Calendars.Add(new CalendarInfo { RemoteId = "ms-cal", Name = "Calendar", IsDefault = true });
        rig.MsApi.Events["ms-cal"] = [Ev.At("m1", "2026-12-21T09:00", "2026-12-21T10:00", "Dentist")];
        rig.GoogleApi.Calendars.Add(new CalendarInfo { RemoteId = "g-cal", Name = "Me" });
        rig.GoogleApi.Events["g-cal"] = [Ev.AllDay("g1", "2026-12-21", title: "Holiday")];
        await rig.Credentials.SetPasswordAsync(Gmail.Id, "google-refresh");
        var changed = 0;
        rig.Service.Changed += (_, _) => changed++;

        var results = await rig.Service.SyncAllAsync([Outlook, Gmail, Imap]);

        Assert.Equal([CalendarSyncOutcome.Synced, CalendarSyncOutcome.Synced, CalendarSyncOutcome.NotSupported],
            results.Select(r => r.Outcome));
        Assert.Equal(2, changed);
        Assert.Equal("google-refresh", Assert.Single(rig.GoogleAccess.SecretsSeen));
        Assert.Equal(CalendarWindow.Around(rig.Clock.GetUtcNow()), rig.MsApi.WindowsAsked.Single());
        Assert.Equal(DateTimeOffset.Parse("2026-09-01T00:00Z"), rig.MsApi.WindowsAsked.Single().StartUtc);
        Assert.Equal(DateTimeOffset.Parse("2028-01-01T00:00Z"), rig.MsApi.WindowsAsked.Single().EndUtc);

        var day = new DateOnly(2026, 12, 21);
        var events = await rig.Service.GetEventsAsync(day, day, TimeZoneInfo.Utc);
        Assert.Equal(["Holiday", "Dentist"], events.Select(e => e.Title));
        Assert.Equal(2, (await rig.Service.GetCalendarsAsync()).Count);
    }

    [Fact]
    public async Task Missing_permission_is_reported_and_Connect_fixes_it()
    {
        await using var rig = await Rig.CreateAsync();
        rig.GoogleApi.Calendars.Add(new CalendarInfo { RemoteId = "g-cal", Name = "Me" });
        rig.GoogleAccess.Throw = new CalendarAccessRequiredException("allow it please");

        var status = await rig.Service.SyncAccountAsync(Gmail);
        Assert.Equal(CalendarSyncOutcome.NeedsAccess, status.Outcome);
        Assert.Equal("allow it please", status.Message);
        Assert.Equal(CalendarSyncOutcome.NeedsAccess, rig.Service.GetStatus(Gmail).Outcome);

        var connected = await rig.Service.ConnectAsync(Gmail);

        Assert.Equal(CalendarSyncOutcome.Synced, connected.Outcome);
        Assert.Equal(1, rig.GoogleAccess.Grants);
        Assert.Equal("new-refresh-token", await rig.Credentials.GetPasswordAsync(Gmail.Id));
        Assert.Single(await rig.Service.GetCalendarsAsync());
    }

    [Fact]
    public async Task Expired_sign_in_and_network_errors_are_reported_not_thrown()
    {
        await using var rig = await Rig.CreateAsync();
        rig.MsAccess.Throw = new SignInRequiredException("sign in again");
        rig.GoogleAccess.Throw = new HttpRequestException("offline");

        var results = await rig.Service.SyncAllAsync([Outlook, Gmail]);

        Assert.Equal([CalendarSyncOutcome.NeedsSignIn, CalendarSyncOutcome.Failed], results.Select(r => r.Outcome));
        Assert.Equal(CalendarSyncOutcome.NotSynced, rig.Service.GetStatus(Outlook with { Id = Guid.NewGuid() }).Outcome);
        Assert.Equal(CalendarSyncOutcome.NotSupported, rig.Service.GetStatus(Imap).Outcome);
    }

    [Fact]
    public async Task Hidden_calendars_drop_out_of_the_event_list()
    {
        await using var rig = await Rig.CreateAsync();
        rig.MsApi.Calendars.Add(new CalendarInfo { RemoteId = "a", Name = "A" });
        rig.MsApi.Events["a"] = [Ev.At("1", "2026-12-21T09:00", "2026-12-21T10:00")];
        await rig.Service.SyncAccountAsync(Outlook);
        var day = new DateOnly(2026, 12, 21);

        await rig.Service.SetCalendarVisibleAsync((await rig.Service.GetCalendarsAsync()).Single().Id, false);

        Assert.Empty(await rig.Service.GetEventsAsync(day, day, TimeZoneInfo.Utc));
    }

    [Fact]
    public async Task Calendars_of_removed_accounts_are_forgotten_on_the_next_sync()
    {
        await using var rig = await Rig.CreateAsync();
        rig.MsApi.Calendars.Add(new CalendarInfo { RemoteId = "a", Name = "A" });
        await rig.Service.SyncAccountAsync(Outlook);
        Assert.Single(await rig.Service.GetCalendarsAsync());

        await rig.Service.SyncAllAsync([Gmail]);

        Assert.Empty(await rig.Service.GetCalendarsAsync());
    }

    [Fact]
    public void OccursOn_uses_local_days()
    {
        var tokyo = TimeZoneInfo.CreateCustomTimeZone("UTC+9", TimeSpan.FromHours(9), "UTC+9", "UTC+9");
        // 20:00 UTC on the 20th is 05:00 on the 21st in UTC+9.
        var e = Ev.At("1", "2026-12-20T20:00", "2026-12-20T21:00");
        Assert.True(CalendarService.OccursOn(e, new DateOnly(2026, 12, 21), tokyo));
        Assert.False(CalendarService.OccursOn(e, new DateOnly(2026, 12, 20), tokyo));
        Assert.True(CalendarService.OccursOn(e, new DateOnly(2026, 12, 20), TimeZoneInfo.Utc));

        var allDay = Ev.AllDay("2", "2026-12-24", days: 2);
        Assert.True(CalendarService.OccursOn(allDay, new DateOnly(2026, 12, 25), tokyo));
        Assert.False(CalendarService.OccursOn(allDay, new DateOnly(2026, 12, 26), tokyo));

        var zeroLength = Ev.At("3", "2026-12-20T00:00", "2026-12-20T00:00");
        Assert.True(CalendarService.OccursOn(zeroLength, new DateOnly(2026, 12, 20), TimeZoneInfo.Utc));
    }
}
