using System.Globalization;

namespace WinUIMail.Core.Appearance;

/// <summary>A named color that can mark an account, as "#RRGGBB".</summary>
public sealed record AccountColor(string Name, string Hex)
{
    public byte R => Channel(1);
    public byte G => Channel(3);
    public byte B => Channel(5);

    private byte Channel(int at) => byte.Parse(Hex.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
}

/// <summary>
/// The colors offered for marking accounts, and how a new account gets one. Each color is
/// mid-strength so it reads on both the light and dark theme.
/// </summary>
public static class AccountColors
{
    public static IReadOnlyList<AccountColor> Palette { get; } =
    [
        new("Blue", "#0078D4"),
        new("Red", "#D13438"),
        new("Green", "#107C10"),
        new("Orange", "#CA5010"),
        new("Purple", "#8764B8"),
        new("Teal", "#038387"),
        new("Pink", "#E3008C"),
        new("Gold", "#C19C00"),
        new("Indigo", "#4F6BED"),
        new("Brown", "#8E562E"),
        new("Gray", "#69797E"),
        new("Lime", "#7FB800"),
    ];

    /// <summary>Accepts "#RRGGBB" or "RRGGBB" (any case) and returns "#RRGGBB" in upper case.</summary>
    public static bool TryNormalize(string? text, out string hex)
    {
        hex = string.Empty;
        if (text is null) return false;
        var s = text.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length != 6 || !s.All(Uri.IsHexDigit)) return false;
        hex = "#" + s.ToUpperInvariant();
        return true;
    }

    /// <summary>The palette entry with this hex value, or a "Custom" color for anything else.</summary>
    public static AccountColor FromHex(string hex)
    {
        if (!TryNormalize(hex, out var normal)) return Palette[0];
        return Palette.FirstOrDefault(c => c.Hex == normal) ?? new AccountColor("Custom", normal);
    }

    /// <summary>
    /// The color for an account that has none yet: the first palette color no other account
    /// uses, so two accounts never start out the same. With more accounts than colors, it cycles.
    /// </summary>
    public static AccountColor PickUnused(IEnumerable<string> colorsInUse, int accountIndex)
    {
        var used = colorsInUse
            .Select(c => TryNormalize(c, out var h) ? h : null)
            .Where(h => h is not null)
            .ToHashSet();
        return Palette.FirstOrDefault(c => !used.Contains(c.Hex)) ?? Palette[accountIndex % Palette.Count];
    }
}
