namespace WinUIMail.Core.Appearance;

/// <summary>A button above an open message.</summary>
/// <param name="Id">Saved in settings and used as the button's Tag in MailPage.xaml: don't rename.</param>
/// <param name="Label">Its name in Settings.</param>
/// <param name="Glyph">Its icon in Segoe Fluent Icons.</param>
/// <param name="IsAnswer">Answers the message; these are set apart from the rest by a line.</param>
public sealed record ReadingButton(string Id, string Label, string Glyph, bool IsAnswer = false);

/// <summary>A button in the person's order: on the bar, or only in the "..." menu.</summary>
public sealed record ReadingButtonPlace(ReadingButton Button, bool OnBar);

/// <summary>
/// The buttons above an open message, and the person's order of them. Every button always has a place, so none can get
/// lost: one that a new version of Moth adds shows up next to its usual neighbor.
/// </summary>
public static class ReadingButtons
{
    /// <summary>All buttons in their usual order, all on the bar.</summary>
    public static IReadOnlyList<ReadingButton> All { get; } =
    [
        new("reply", "Reply", "\uE8CA", IsAnswer: true),
        new("replyAll", "Reply all", "\uE8C2", IsAnswer: true),
        new("forward", "Forward", "\uE89C", IsAnswer: true),
        new("quickReply", "Quick reply", "\uE8BD", IsAnswer: true),
        new("archive", "Archive", "\uE7B8"),
        new("delete", "Delete", "\uE74D"),
        new("flag", "Flag", "\uE7C1"),
        new("pin", "Pin", "\uE718"),
        new("snooze", "Snooze", "\uE823"),
        new("read", "Mark read or unread", "\uE8C3"),
        new("theme", "Show in light or dark", "\uE706"),
        new("readAloud", "Read aloud", "\uF2B7"),
        new("move", "Move to", "\uE8DE"),
        new("junk", "Junk", "\uE7BA"),
        new("block", "Block sender", "\uE8F8"),
        new("print", "Print", "\uE749"),
        new("save", "Save as", "\uE792"),
        new("browser", "Open in browser", "\uE774"),
    ];

    public static IReadOnlyList<ReadingButtonPlace> Default { get; } = [.. All.Select(b => new ReadingButtonPlace(b, OnBar: true))];

    /// <summary>Reads what <see cref="Save"/> wrote. Unknown and repeated names are skipped, missing buttons put back.</summary>
    public static IReadOnlyList<ReadingButtonPlace> Load(string? saved)
    {
        if (string.IsNullOrWhiteSpace(saved)) return Default;
        var places = new List<ReadingButtonPlace>();
        foreach (var part in saved.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var id = part.TrimStart('-');
            if (All.FirstOrDefault(b => b.Id == id) is { } button && places.All(p => p.Button != button))
                places.Add(new ReadingButtonPlace(button, OnBar: !part.StartsWith('-')));
        }

        for (var i = 0; i < All.Count; i++)
        {
            if (places.Any(p => p.Button == All[i])) continue;
            // After the button it usually follows, which has a place by now.
            var at = i == 0 ? 0 : places.FindIndex(p => p.Button == All[i - 1]) + 1;
            places.Insert(at, new ReadingButtonPlace(All[i], OnBar: true));
        }

        return places;
    }

    /// <summary>The order as text, such as "reply,archive,-junk" (a dash: only in the "..." menu); null for the usual order.</summary>
    public static string? Save(IEnumerable<ReadingButtonPlace> places)
    {
        var list = places.ToList();
        return list.SequenceEqual(Default) ? null : string.Join(',', list.Select(p => (p.OnBar ? "" : "-") + p.Button.Id));
    }
}
