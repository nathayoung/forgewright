using System.Globalization;
using WinUIMail.Core.Calendar;
using WinUIMail.Core.Shipping;

namespace WinUIMail.Core.Widgets;

/// <summary>The event happening now, or else the next one. <paramref name="Progress"/> is 0 to 1, or null if it hasn't begun.</summary>
public sealed record ComingUpFirst(string Label, string Title, string Detail, string Color, double? Progress);

public sealed record ComingUpEvent(string Time, string Title, string Color);

public sealed record ComingUpDay(string Label, IReadOnlyList<ComingUpEvent> Events);

/// <summary>A package on the way. <paramref name="Steps"/>: how many of the four steps are done (shipped, on the way, out for delivery, delivered).</summary>
public sealed record ComingUpPackage(string Title, string StatusText, PackageStatus Status, int Steps);

/// <summary>What the "Coming up" widget shows, already cut to what fits its size.</summary>
public sealed record ComingUp(ComingUpFirst? First, IReadOnlyList<ComingUpDay> Days, int MoreEvents,
    IReadOnlyList<ComingUpPackage> Packages, int MorePackages)
{
    // Heights in the widget, in pixels, rounded up; the card in MothWidgetProvider is laid out to match.
    private const int MediumHeight = 236, LargeHeight = 408;
    private const int FirstHeight = 92, DayHeight = 26, EventHeight = 24, MoreHeight = 22, PackageHeight = 42, PackagesGap = 8;

    private const string NoColor = "#0078D4";

    public bool IsEmpty => First is null && Packages.Count == 0;

    /// <summary>
    /// Works out the widget from the events of the next days (of calendars that are shown), the calendars' colors
    /// (<see cref="CalendarColors.Assign"/>) and the packages still on the way.
    /// </summary>
    public static ComingUp Build(IEnumerable<CalendarEvent> events, IReadOnlyDictionary<long, string> colors,
        IEnumerable<TrackedPackage> packages, DateTimeOffset now, TimeZoneInfo zone, bool large, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var today = DateOnly.FromDateTime(local.DateTime);
        DateTime Local(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, zone).DateTime;
        string ColorOf(CalendarEvent e) => colors.GetValueOrDefault(e.CalendarId, NoColor);
        // Something that began earlier and is still going on belongs under today.
        DateOnly DayOf(CalendarEvent e)
        {
            var day = e.IsAllDay ? e.StartDate : DateOnly.FromDateTime(Local(e.StartUtc));
            return day < today ? today : day;
        }

        var coming = events
            .Where(e => e.IsAllDay ? e.LastDate >= today : e.EndUtc > now)
            .OrderBy(DayOf).ThenByDescending(e => e.IsAllDay).ThenBy(e => e.StartUtc)
            .ToList();

        var first = coming.Where(e => !e.IsAllDay && e.StartUtc <= now).MaxBy(e => e.StartUtc)
            ?? coming.FirstOrDefault(e => !e.IsAllDay)
            ?? coming.FirstOrDefault();
        if (first is not null) coming.Remove(first);

        var waiting = packages
            .OrderBy(p => p.Status switch { PackageStatus.OutForDelivery => 0, PackageStatus.Problem => 1, _ => 2 })
            .ThenByDescending(p => p.UpdatedAt)
            .ToList();
        var shownPackages = waiting.Take(large ? 3 : 1).ToList();

        var room = large ? LargeHeight : MediumHeight;
        if (first is not null) room -= FirstHeight;
        if (shownPackages.Count > 0) room -= PackagesGap + shownPackages.Count * PackageHeight;
        if (waiting.Count > shownPackages.Count) room -= MoreHeight;

        var days = new List<(DateOnly Day, List<ComingUpEvent> Events)>();
        var shown = 0;
        foreach (var e in coming)
        {
            var day = DayOf(e);
            var needed = EventHeight + (days.Count == 0 || days[^1].Day != day ? DayHeight : 0);
            var isLast = shown == coming.Count - 1;
            if (room < needed + (isLast ? 0 : MoreHeight)) break;
            room -= needed;
            if (days.Count == 0 || days[^1].Day != day) days.Add((day, []));
            days[^1].Events.Add(new ComingUpEvent(
                e.IsAllDay || DateOnly.FromDateTime(Local(e.StartUtc)) < today ? "All day" : Local(e.StartUtc).ToString("t", culture),
                TitleOf(e), ColorOf(e)));
            shown++;
        }

        return new ComingUp(
            first is null ? null : Describe(first),
            days.Select(d => new ComingUpDay(DayName(d.Day).ToUpper(culture), d.Events)).ToList(),
            coming.Count - shown,
            shownPackages.Select(p => new ComingUpPackage(p.Title, ShippingEmails.Describe(p.Status), p.Status, StepsOf(p.Status))).ToList(),
            waiting.Count - shownPackages.Count);

        string DayName(DateOnly day) => (day.DayNumber - today.DayNumber) switch
        {
            0 => "Today",
            1 => "Tomorrow",
            < 7 => day.ToString("dddd", culture),
            _ => day.ToString("dddd, MMM d", culture), // the same weekday as today
        };

        ComingUpFirst Describe(CalendarEvent e)
        {
            if (e.IsAllDay) return new ComingUpFirst(DayName(DayOf(e)).ToUpper(culture), TitleOf(e), "All day", ColorOf(e), null);

            var start = Local(e.StartUtc);
            if (e.StartUtc <= now)
            {
                var end = Local(e.EndUtc);
                var until = DateOnly.FromDateTime(end) == today ? end.ToString("t", culture) : $"{end.ToString("ddd", culture)} {end.ToString("t", culture)}";
                return new ComingUpFirst("NOW", TitleOf(e), $"until {until} · {Span(e.EndUtc - now)} left", ColorOf(e),
                    (now - e.StartUtc) / (e.EndUtc - e.StartUtc));
            }

            var time = start.ToString("t", culture);
            var day = DateOnly.FromDateTime(start);
            return new ComingUpFirst("NEXT", TitleOf(e),
                day == today ? $"{time} · in {Span(e.StartUtc - now)}" : $"{DayName(day)}, {time}", ColorOf(e), null);
        }
    }

    private static string TitleOf(CalendarEvent e) => string.IsNullOrWhiteSpace(e.Title) ? "(No title)" : e.Title;

    private static int StepsOf(PackageStatus status) => status switch
    {
        PackageStatus.LabelCreated => 1,
        PackageStatus.InTransit or PackageStatus.Problem => 2,
        PackageStatus.OutForDelivery => 3,
        PackageStatus.Delivered => 4,
        _ => 0,
    };

    /// <summary>"25 min", "1 h 20 min", "7 h" or "3 days".</summary>
    private static string Span(TimeSpan span)
    {
        var minutes = (int)Math.Ceiling(span.TotalMinutes);
        if (minutes < 60) return $"{minutes} min";
        if (minutes < 120) return minutes == 60 ? "1 h" : $"1 h {minutes - 60} min";
        if (minutes < 48 * 60) return $"{minutes / 60} h";
        return $"{minutes / (24 * 60)} days";
    }
}
