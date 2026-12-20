namespace WinUIMail.Core.Appearance;

/// <summary>How big the text of an open message is (Settings, or Ctrl+Plus / Ctrl+Minus in the reading pane).</summary>
public enum ReadingTextSize
{
    Small = 0,
    Normal = 1,
    Large = 2,
    Larger = 3,
}

public static class ReadingTextSizes
{
    /// <summary>Windows' standard body text size, in view pixels.</summary>
    public const double NormalFontSize = 14;

    /// <summary>How much bigger than normal: 0.9, 1, 1.15 or 1.3.</summary>
    public static double Scale(this ReadingTextSize size) => size switch
    {
        ReadingTextSize.Small => 0.9,
        ReadingTextSize.Large => 1.15,
        ReadingTextSize.Larger => 1.3,
        _ => 1.0,
    };

    public static double FontSize(this ReadingTextSize size) => Math.Round(NormalFontSize * size.Scale());

    /// <summary>One step bigger (or smaller), stopping at the ends.</summary>
    public static ReadingTextSize Step(this ReadingTextSize size, int by) =>
        (ReadingTextSize)Math.Clamp((int)size + by, (int)ReadingTextSize.Small, (int)ReadingTextSize.Larger);
}
