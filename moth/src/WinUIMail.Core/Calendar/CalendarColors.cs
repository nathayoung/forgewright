namespace WinUIMail.Core.Calendar;

/// <summary>Which color each calendar is drawn in, the same everywhere in Moth.</summary>
public static class CalendarColors
{
    /// <summary>Colors for calendars that don't come with one.</summary>
    private static readonly string[] Fallback = ["#0078D4", "#8764B8", "#038387", "#CA5010", "#498205", "#C239B3"];

    /// <summary>Whether this calendar takes its account's color instead of its own: only an account's main calendar does.</summary>
    public static bool FollowsAccount(CalendarInfo calendar, bool matchAccounts) => matchAccounts && calendar.IsDefault;

    /// <param name="calendars">All calendars, in the store's order.</param>
    /// <param name="accountColor">An account's color as #RRGGBB, or null if it has none yet.</param>
    /// <param name="matchAccounts">The "Match calendar colors to accounts" setting.</param>
    /// <returns>#RRGGBB by calendar <see cref="CalendarInfo.Id"/>.</returns>
    public static IReadOnlyDictionary<long, string> Assign(IEnumerable<CalendarInfo> calendars, Func<Guid, string?> accountColor,
        bool matchAccounts)
    {
        var colors = new Dictionary<long, string>();
        var fallback = 0;
        foreach (var c in calendars)
        {
            // Counted even when the account's color wins, so the switch never changes the other calendars.
            var own = Valid(c.DisplayColor) ?? Fallback[fallback++ % Fallback.Length];
            colors[c.Id] = FollowsAccount(c, matchAccounts) ? Valid(accountColor(c.AccountId)) ?? own : own;
        }
        return colors;
    }

    private static string? Valid(string? hex) => Appearance.AccountColors.TryNormalize(hex, out var normal) ? normal : null;
}
