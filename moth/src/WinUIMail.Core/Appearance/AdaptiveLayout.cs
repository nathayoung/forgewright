namespace WinUIMail.Core.Appearance;

/// <summary>
/// The size rules the app follows when its window gets small: when the folder pane tucks away,
/// when the message list and the open message stop fitting side by side, and how far the
/// person can drag the divider between them. Sizes are in view pixels (what XAML calls width).
/// </summary>
public static class AdaptiveLayout
{
    /// <summary>Below this window width the folder pane hides and opens over the page from the title bar button.</summary>
    public const double FolderPaneOverlayWidth = 800;

    /// <summary>Narrowest the message list may be dragged.</summary>
    public const double MinListWidth = 260;

    /// <summary>Narrowest the reading pane may get next to the list.</summary>
    public const double MinReadingWidth = 360;

    /// <summary>Default message list width (reading pane on the right).</summary>
    public const double DefaultListWidth = 380;

    /// <summary>Default share of the height the list takes when the reading pane is at the bottom.</summary>
    public const double DefaultListFraction = 0.4;

    /// <summary>Lowest a list or reading pane may get when stacked (reading pane at the bottom).</summary>
    public const double MinStackedHeight = 180;

    /// <summary>
    /// Where the reading pane really goes at this page size. The person's choice wins whenever it
    /// fits; when the list and the message no longer fit side by side (or stacked), the page shows
    /// one at a time, like <see cref="ReadingPanePosition.Off"/>, until the window is bigger again.
    /// </summary>
    public static ReadingPanePosition Effective(ReadingPanePosition chosen, double pageWidth, double pageHeight) => chosen switch
    {
        ReadingPanePosition.Right when pageWidth > 0 && pageWidth < MinListWidth + MinReadingWidth => ReadingPanePosition.Off,
        ReadingPanePosition.Bottom when pageHeight > 0 && pageHeight < 2 * MinStackedHeight => ReadingPanePosition.Off,
        _ => chosen,
    };

    /// <summary>The list width to use: the wanted width, kept so the reading pane still fits next to it.</summary>
    public static double ClampListWidth(double wanted, double pageWidth)
    {
        if (double.IsNaN(wanted) || wanted <= 0) wanted = DefaultListWidth;
        var max = Math.Max(MinListWidth, pageWidth - MinReadingWidth);
        return Math.Clamp(wanted, MinListWidth, max);
    }

    /// <summary>The list's share of the height (reading pane at the bottom), kept between 20% and 80%.</summary>
    public static double ClampListFraction(double wanted) =>
        double.IsNaN(wanted) || wanted <= 0 ? DefaultListFraction : Math.Clamp(wanted, 0.2, 0.8);
}
