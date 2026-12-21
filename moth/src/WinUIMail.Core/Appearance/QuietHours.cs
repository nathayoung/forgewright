namespace WinUIMail.Core.Appearance;

/// <summary>When mail and package notifications stay silent (Settings > Notifications). Event reminders always come.</summary>
/// <param name="Start">Minutes after midnight.</param>
/// <param name="End">Minutes after midnight; before <paramref name="Start"/> means the next morning. The same as Start: no quiet hours.</param>
/// <param name="Weekends">All of Saturday and Sunday too.</param>
public sealed record QuietHours(int Start, int End, bool Weekends)
{
    public const int DefaultStart = 22 * 60;
    public const int DefaultEnd = 7 * 60;

    public bool IsQuiet(DateTime local)
    {
        if (Weekends && local.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) return true;
        var minute = local.Hour * 60 + local.Minute;
        return Start <= End ? minute >= Start && minute < End : minute >= Start || minute < End;
    }
}
