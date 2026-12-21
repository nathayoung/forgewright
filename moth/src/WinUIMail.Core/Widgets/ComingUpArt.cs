using WinUIMail.Core.Shipping;

namespace WinUIMail.Core.Widgets;

/// <summary>
/// The widget's small pictures, as data: links. See-through, and in colors that read on both light and dark.
/// Drawn at twice their shown size, so they stay sharp on high-resolution screens.
/// </summary>
public static class ComingUpArt
{
    private const string Neutral = "#808080";
    private const string Good = "#2EA043";
    private const string Bad = "#D13438";
    private const int LineWidth = 536;

    /// <summary>The thin upright bar next to an event, shown 4 pixels wide.</summary>
    public static string Bar(string color, int height) =>
        new TinyPng(8, height * 2).Fill(0, 0, 8, height * 2, 4, color).ToDataUri();

    /// <summary>A light wash of the color, behind the first event.</summary>
    public static string Tint(string color) => new TinyPng(8, 8).Fill(-8, -8, 24, 24, 0, color, 0.22).ToDataUri();

    public static string Progress(string color, double done)
    {
        const int h = 8;
        var filled = Math.Max(h, LineWidth * Math.Clamp(done, 0, 1));
        return new TinyPng(LineWidth, h).Fill(0, 0, LineWidth, h, 4, Neutral, 0.4).Fill(0, 0, filled, h, 4, color).ToDataUri();
    }

    /// <summary>Four dots on a line, filled up to where the package is.</summary>
    public static string Track(PackageStatus status, int steps)
    {
        const int h = 20, dot = 16, count = 4;
        var color = status switch
        {
            PackageStatus.Problem => Bad,
            PackageStatus.OutForDelivery or PackageStatus.Delivered => Good,
            _ => "#0078D4",
        };
        var gap = (LineWidth - dot) / (double)(count - 1);
        var png = new TinyPng(LineWidth, h).Fill(dot / 2.0, h / 2.0 - 2, LineWidth - dot, 4, 2, Neutral, 0.4);
        if (steps > 1) png.Fill(dot / 2.0, h / 2.0 - 2, gap * (steps - 1), 4, 2, color);
        for (var i = 0; i < count; i++) png.Fill(i * gap, (h - dot) / 2.0, dot, dot, dot / 2.0, i < steps ? color : Neutral);
        return png.ToDataUri();
    }
}
