using System.Globalization;
using System.IO.Compression;
using WinUIMail.Core.Calendar;
using WinUIMail.Core.Shipping;
using WinUIMail.Core.Widgets;

namespace WinUIMail.Core.Tests.Widgets;

public class ComingUpTests
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
    // A Monday, 9:30.
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-21T09:30:00Z", CultureInfo.InvariantCulture);
    private static readonly Dictionary<long, string> Colors = new() { [1] = "#107C10" };

    private static DateTimeOffset At(string time) => DateTimeOffset.Parse(time + "Z", CultureInfo.InvariantCulture);

    private static CalendarEvent Event(string title, string start, string end, bool allDay = false) =>
        new() { RemoteId = title, CalendarId = 1, Title = title, StartUtc = At(start), EndUtc = At(end), IsAllDay = allDay };

    private static CalendarEvent Day(string title, string first, string dayAfterLast) =>
        Event(title, first + "T00:00", dayAfterLast + "T00:00", allDay: true);

    private static TrackedPackage Package(string name, PackageStatus status, int hoursAgo = 1) =>
        new() { TrackingNumber = name, Name = name, Status = status, UpdatedAt = Now.AddHours(-hoursAgo) };

    private static ComingUp Build(CalendarEvent[] events, TrackedPackage[]? packages = null, bool large = true) =>
        ComingUp.Build(events, Colors, packages ?? [], Now, TimeZoneInfo.Utc, large, Us);

    private static string Time(string time) => At(time).DateTime.ToString("t", Us);

    [Fact]
    public void The_event_happening_now_comes_first_with_its_progress()
    {
        var first = Build([Event("Lunch", "2026-12-21T12:00", "2026-12-21T13:00"), Event("Work", "2026-12-21T08:30", "2026-12-21T12:30")]).First!;
        Assert.Equal(("NOW", "Work", "#107C10"), (first.Label, first.Title, first.Color));
        Assert.Equal($"until {Time("2026-12-21T12:30")} · 3 h left", first.Detail);
        Assert.Equal(0.25, first.Progress);
    }

    [Theory]
    [InlineData("2026-12-21T09:55", " · in 25 min")]
    [InlineData("2026-12-21T10:50", " · in 1 h 20 min")]
    [InlineData("2026-12-21T14:30", " · in 5 h")]
    public void The_next_event_today_says_how_long_until_it_starts(string start, string expected)
    {
        var first = Build([Event("Call", start, "2026-12-21T18:00")]).First!;
        Assert.Equal(("NEXT", Time(start) + expected), (first.Label, first.Detail));
        Assert.Null(first.Progress);
    }

    [Fact]
    public void Later_events_are_grouped_by_day_with_all_day_events_first()
    {
        var card = Build([
            Event("Next", "2026-12-21T10:00", "2026-12-21T11:00"),
            Event("PT", "2026-12-22T08:00", "2026-12-22T09:00"),
            Day("Trip", "2026-12-20", "2026-12-23"), // began yesterday
            Day("Holiday", "2026-12-22", "2026-12-23"),
            Event("Sync", "2026-12-23T10:00", "2026-12-23T11:00"),
        ]);
        Assert.Equal(["TODAY", "TOMORROW", "WEDNESDAY"], card.Days.Select(d => d.Label));
        Assert.Equal([("All day", "Trip")], card.Days[0].Events.Select(e => (e.Time, e.Title)));
        Assert.Equal([("All day", "Holiday"), (Time("2026-12-22T08:00"), "PT")], card.Days[1].Events.Select(e => (e.Time, e.Title)));
    }

    [Fact]
    public void With_only_all_day_events_the_first_one_leads()
    {
        var first = Build([Day("Birthday", "2026-12-22", "2026-12-23")]).First!;
        Assert.Equal(("TOMORROW", "Birthday", "All day"), (first.Label, first.Title, first.Detail));
    }

    [Fact]
    public void Events_that_are_over_are_left_out() =>
        Assert.True(Build([Event("Early", "2026-12-21T07:00", "2026-12-21T08:00"), Day("Past", "2026-12-20", "2026-12-21")]).IsEmpty);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_does_not_fit_is_counted(bool large)
    {
        var events = Enumerable.Range(0, 20).Select(i => Event($"E{i}", $"2026-12-22T{i:00}:00", $"2026-12-22T{i:00}:30")).ToArray();
        var packages = Enumerable.Range(0, 5).Select(i => Package($"P{i}", PackageStatus.InTransit)).ToArray();
        var card = Build(events, packages, large);
        var shown = card.Days.Sum(d => d.Events.Count);
        Assert.InRange(shown, 1, 19);
        Assert.Equal(20, 1 + shown + card.MoreEvents);
        Assert.Equal(5, card.Packages.Count + card.MorePackages);
    }

    [Fact]
    public void A_usual_day_fits_the_large_widget()
    {
        var card = Build([
            Event("Work", "2026-12-21T08:00", "2026-12-21T16:30"), Event("Work", "2026-12-22T08:00", "2026-12-22T16:30"),
            Event("Work", "2026-12-23T08:00", "2026-12-23T16:30"), Event("PT", "2026-12-23T08:00", "2026-12-23T09:00"),
        ], [Package("Candles", PackageStatus.Unknown), Package("Maps", PackageStatus.OutForDelivery)]);
        Assert.Equal((0, 0), (card.MoreEvents, card.MorePackages));
    }

    [Fact]
    public void Packages_out_for_delivery_lead_then_problems_then_the_newest()
    {
        var card = Build([], [
            Package("New", PackageStatus.InTransit), Package("Stuck", PackageStatus.Problem, 5), Package("Today", PackageStatus.OutForDelivery, 9),
        ]);
        Assert.Equal(["Today", "Stuck", "New"], card.Packages.Select(p => p.Title));
        Assert.Equal([3, 2, 2], card.Packages.Select(p => p.Steps));
        Assert.False(card.IsEmpty);
    }

    [Fact]
    public void A_picture_is_a_valid_png_with_the_painted_color()
    {
        var png = new TinyPng(4, 2).Fill(-4, -4, 12, 12, 0, "#107C10").ToPng();
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], png[..4]);
        // The IEND chunk of every PNG, with its well-known checksum.
        Assert.Equal([0, 0, 0, 0, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82], png[^12..]);
        using var data = new MemoryStream(png, 41, png.Length - 41 - 16); // after signature, IHDR and the IDAT header
        using var zip = new ZLibStream(data, CompressionMode.Decompress);
        var row = new byte[17];
        zip.ReadExactly(row);
        Assert.Equal([0, 0x10, 0x7C, 0x10, 0xFF], row[..5]);
    }
}
