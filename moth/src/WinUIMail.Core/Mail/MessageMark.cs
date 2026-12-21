using WinUIMail.Core.Model;

namespace WinUIMail.Core.Mail;

/// <summary>
/// Moth's own marks on a message, kept on this PC (mail servers have no such thing): pinned to the top of its list,
/// or snoozed (hidden until a time, then back at the top as unread). Keyed by Message-ID, so the mark follows the
/// message when it is moved to another folder.
/// </summary>
public sealed record MessageMark
{
    public Guid AccountId { get; init; }

    public required string Key { get; init; }

    public bool Pinned { get; init; }

    /// <summary>Hidden until this time; null when not snoozed.</summary>
    public DateTimeOffset? SnoozedUntilUtc { get; init; }

    /// <summary>When a snooze last ended: the message sorts as if it arrived then.</summary>
    public DateTimeOffset? WokeUtc { get; init; }

    /// <summary>The person allowed this message's pictures to load from the sender's server.</summary>
    public bool ShowImages { get; init; }

    /// <summary>Light or dark for this message alone.</summary>
    public MessageTheme Theme { get; init; }

    public bool IsSnoozed(DateTimeOffset now) => SnoozedUntilUtc is { } until && until > now;

    /// <summary>The key for a message: its Message-ID, or folder and UID when it has none.</summary>
    public static string KeyFor(MessageSummary message) =>
        message.MessageId is { Length: > 0 } id ? id : $"#{message.FolderId}:{message.Uid}";
}

/// <summary>The colors the reading pane shows a message in. Stored by number: don't renumber.</summary>
public enum MessageTheme
{
    /// <summary>The same as the rest of Moth. The default.</summary>
    App = 0,
    Light = 1,
    Dark = 2,
}

/// <summary>The usual snooze choices, worked out from the current time.</summary>
public static class SnoozeTimes
{
    /// <summary>Hour (0-23) that "Tomorrow" and "Next week" come back at (Settings). 8 AM unless changed.</summary>
    public static int MorningHour { get; set; } = 8;

    /// <summary>Hour (0-23) that "This weekend" comes back at on Saturday (Settings). 9 AM unless changed.</summary>
    public static int WeekendHour { get; set; } = 9;

    /// <summary>How many hours "Later today" waits (Settings). 3 unless changed.</summary>
    public static int LaterTodayHours { get; set; } = 3;

    /// <summary>
    /// Later today (<see cref="LaterTodayHours"/> on, rounded up to the hour; tomorrow morning when that's past 8 PM).
    /// </summary>
    public static DateTime LaterToday(DateTime now)
    {
        var t = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, now.Kind).AddHours(LaterTodayHours);
        if (now.Minute > 0) t = t.AddHours(1);
        return t.Date == now.Date && t.Hour < 21 ? t : Tomorrow(now);
    }

    /// <summary>Tomorrow at <see cref="MorningHour"/>.</summary>
    public static DateTime Tomorrow(DateTime now) => now.Date.AddDays(1).AddHours(MorningHour);

    /// <summary>Saturday at <see cref="WeekendHour"/> (next week's Saturday when it's already the weekend).</summary>
    public static DateTime ThisWeekend(DateTime now)
    {
        var days = ((int)DayOfWeek.Saturday - (int)now.DayOfWeek + 7) % 7;
        if (days == 0 || now.DayOfWeek == DayOfWeek.Sunday) days = days == 0 ? 7 : 6;
        return now.Date.AddDays(days).AddHours(WeekendHour);
    }

    /// <summary>Next Monday at <see cref="MorningHour"/>.</summary>
    public static DateTime NextWeek(DateTime now)
    {
        var days = ((int)DayOfWeek.Monday - (int)now.DayOfWeek + 7) % 7;
        if (days == 0) days = 7;
        return now.Date.AddDays(days).AddHours(MorningHour);
    }
}
