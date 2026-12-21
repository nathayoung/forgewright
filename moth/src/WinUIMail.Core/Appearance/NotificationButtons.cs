namespace WinUIMail.Core.Appearance;

/// <summary>A button a notification can have. The id is saved in settings and sent back on a click: don't rename.</summary>
public sealed record NotificationButton(string Id, string Label);

/// <summary>The buttons on notifications: which there are, and the person's choice of up to three.</summary>
public static class NotificationButtons
{
    public const int Max = 3;

    public const string Read = "read", Archive = "archive", Delete = "delete", Flag = "flag", Pin = "pin",
        Snooze = "snooze", Junk = "junk", Reply = "reply";
    public const string Join = "join", SnoozeFive = "snooze5", SnoozeStart = "snoozeStart", Dismiss = "dismiss";

    public static IReadOnlyList<NotificationButton> Mail { get; } =
    [
        new(Read, "Mark as read"), new(Archive, "Archive"), new(Delete, "Delete"), new(Flag, "Flag"), new(Pin, "Pin"),
        new(Snooze, "Snooze until tomorrow"), new(Junk, "Junk"), new(Reply, "Reply"),
    ];

    public static IReadOnlyList<NotificationButton> Reminder { get; } =
    [
        new(Join, "Join"), new(SnoozeFive, "Snooze 5 min"), new(SnoozeStart, "Snooze until it starts"), new(Dismiss, "Dismiss"),
    ];

    public static IReadOnlyList<string> MailDefault { get; } = [Read, Archive];
    public static IReadOnlyList<string> ReminderDefault { get; } = [Join, SnoozeFive];

    /// <summary>Reads what <see cref="Save"/> wrote; null (never changed) gives the usual buttons, empty gives none.</summary>
    public static IReadOnlyList<string> Load(string? saved, IReadOnlyList<NotificationButton> all, IReadOnlyList<string> usual) =>
        saved is null
            ? usual
            : saved.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(id => all.Any(b => b.Id == id)).Distinct().Take(Max).ToList();

    public static string Save(IEnumerable<string> ids) => string.Join(',', ids);

    /// <summary>
    /// Puts a button (or null for none) in place <paramref name="slot"/>. One already in another place trades places
    /// with it, so no button is there twice.
    /// </summary>
    public static IReadOnlyList<string> Choose(IReadOnlyList<string> current, int slot, string? id)
    {
        var slots = new string?[Max];
        for (var i = 0; i < Math.Min(current.Count, Max); i++) slots[i] = current[i];
        var other = id is null ? -1 : Array.IndexOf(slots, id);
        if (other >= 0) slots[other] = slots[slot];
        slots[slot] = id;
        return slots.OfType<string>().ToList();
    }
}
