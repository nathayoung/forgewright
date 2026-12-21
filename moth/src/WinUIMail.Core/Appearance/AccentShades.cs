namespace WinUIMail.Core.Appearance;

/// <summary>
/// The accent color with the lighter and darker shades Windows controls use, as "#RRGGBB". Dark mode uses Light2 for
/// buttons and Light3 for links; light mode uses Dark1 and Dark2. Those four always stand out enough to read.
/// </summary>
public sealed record AccentShades(string Base, string Light1, string Light2, string Light3, string Dark1, string Dark2, string Dark3)
{
    // The lightest background text sits on in dark mode, and the darkest in light mode.
    private const string DarkPage = "#2C2C2C";
    private const string LightPage = "#F3F3F3";

    /// <summary>Shades made from one color.</summary>
    public static AccentShades From(string hex)
    {
        var color = AccountColors.FromHex(hex).Hex;
        return new AccentShades(color, Mix(color, 255, 0.2), Mix(color, 255, 0.4), Mix(color, 255, 0.6),
            Mix(color, 0, 0.15), Mix(color, 0, 0.3), Mix(color, 0, 0.45)).Readable();
    }

    /// <summary>
    /// The same shades, with those used for buttons and links moved further from the page where they are too close to it.
    /// Windows' own shades of a dark or gray accent color can be.
    /// </summary>
    public AccentShades Readable() => this with
    {
        Light2 = Until(Light2, DarkPage, 4.5, 255),
        Light3 = Until(Light3, DarkPage, 7, 255),
        Dark1 = Until(Dark1, LightPage, 4.5, 0),
        Dark2 = Until(Dark2, LightPage, 5.5, 0),
    };

    /// <summary>How far apart two colors are in brightness, from 1 (same) to 21 (black on white); 4.5 is the usual minimum for text.</summary>
    public static double Contrast(string a, string b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static string Until(string hex, string page, double contrast, byte toward)
    {
        var result = hex;
        for (var step = 1; step <= 20 && Contrast(result, page) < contrast; step++) result = Mix(hex, toward, step * 0.05);
        return result;
    }

    /// <summary>Moves a color toward white (255) or black (0); 0 leaves it, 1 goes all the way.</summary>
    private static string Mix(string hex, byte toward, double amount)
    {
        var c = AccountColors.FromHex(hex);
        byte M(byte v) => (byte)Math.Round(v + (toward - v) * amount);
        return $"#{M(c.R):X2}{M(c.G):X2}{M(c.B):X2}";
    }

    private static double Luminance(string hex)
    {
        var c = AccountColors.FromHex(hex);
        static double L(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
    }
}
