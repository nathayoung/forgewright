namespace WinUIMail.Core.Calendar;

/// <summary>A reminder that is due now.</summary>
/// <param name="Event">The event it is for.</param>
/// <param name="StartsAt">When the event starts (for all-day events, local midnight of its first day).</param>
public sealed record DueReminder(CalendarEvent Event, DateTimeOffset StartsAt);

/// <summary>
/// Decides which event reminders are due. The app calls <see cref="GetDueAsync"/> every half
/// minute and shows a Windows notification for each result. Each reminder is returned once.
/// Reminders that came due while Moth was closed are skipped, except ones from the last few
/// minutes, so opening Moth doesn't bring a pile of old reminders.
/// </summary>
public sealed class CalendarReminders(CalendarStore store, TimeProvider? clock = null, TimeZoneInfo? zone = null)
{
    /// <summary>How far back a reminder can be and still be shown (covers sleep and a late first check).</summary>
    public static readonly TimeSpan GracePeriod = TimeSpan.FromMinutes(5);

    /// <summary>The longest reminder Moth looks for (Outlook and Google allow up to 4 weeks).</summary>
    private static readonly TimeSpan LongestReminder = TimeSpan.FromDays(28);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly HashSet<(long EventId, DateTimeOffset Start)> _shown = [];
    private DateTimeOffset? _lastCheck;

    /// <summary>Reminders that came due since the last call (or within <see cref="GracePeriod"/> on the first call).</summary>
    public async Task<IReadOnlyList<DueReminder>> GetDueAsync(CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow();
        var since = _lastCheck is { } last && now - last < GracePeriod ? last : now - GracePeriod;
        _lastCheck = now;
        var tz = zone ?? TimeZoneInfo.Local;

        // Events starting from a bit ago up to the longest reminder ahead.
        var events = await store.GetEventsAsync(now - GracePeriod - TimeSpan.FromDays(1), now + LongestReminder, true, ct)
            .ConfigureAwait(false);

        var due = new List<DueReminder>();
        foreach (var e in events)
        {
            if (e.ReminderMinutes is not { } minutes || e.MyResponse == EventResponse.Declined) continue;
            var start = e.IsAllDay ? CalendarService.LocalMidnightUtc(e.StartDate, tz) : e.StartUtc;
            var fireAt = start - TimeSpan.FromMinutes(minutes);
            if (fireAt > now || fireAt <= since) continue;
            if (_shown.Add((e.Id, start))) due.Add(new DueReminder(e, start));
        }

        // Forget reminders for events long over, so the set doesn't grow forever.
        _shown.RemoveWhere(k => k.Start < now - TimeSpan.FromDays(2));
        return due.OrderBy(d => d.StartsAt).ToList();
    }
}
