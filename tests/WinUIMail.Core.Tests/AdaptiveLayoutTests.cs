using WinUIMail.Core.Appearance;

namespace WinUIMail.Core.Tests;

public class AdaptiveLayoutTests
{
    [Fact]
    public void Reading_pane_choice_is_kept_when_it_fits()
    {
        Assert.Equal(ReadingPanePosition.Right, AdaptiveLayout.Effective(ReadingPanePosition.Right, 1000, 700));
        Assert.Equal(ReadingPanePosition.Bottom, AdaptiveLayout.Effective(ReadingPanePosition.Bottom, 500, 700));
        Assert.Equal(ReadingPanePosition.Off, AdaptiveLayout.Effective(ReadingPanePosition.Off, 1000, 700));
    }

    [Fact]
    public void Narrow_or_short_pages_show_one_pane_at_a_time()
    {
        Assert.Equal(ReadingPanePosition.Off, AdaptiveLayout.Effective(ReadingPanePosition.Right, 500, 700));
        Assert.Equal(ReadingPanePosition.Off, AdaptiveLayout.Effective(ReadingPanePosition.Bottom, 1000, 300));
    }

    [Fact]
    public void List_width_leaves_room_for_the_reading_pane()
    {
        Assert.Equal(380, AdaptiveLayout.ClampListWidth(380, 1200));
        Assert.Equal(1000 - AdaptiveLayout.MinReadingWidth, AdaptiveLayout.ClampListWidth(900, 1000));
        Assert.Equal(AdaptiveLayout.MinListWidth, AdaptiveLayout.ClampListWidth(100, 1200));
        Assert.Equal(AdaptiveLayout.DefaultListWidth, AdaptiveLayout.ClampListWidth(double.NaN, 1200));
    }

    [Fact]
    public void List_fraction_stays_between_a_fifth_and_four_fifths()
    {
        Assert.Equal(0.2, AdaptiveLayout.ClampListFraction(0.05));
        Assert.Equal(0.8, AdaptiveLayout.ClampListFraction(0.95));
        Assert.Equal(AdaptiveLayout.DefaultListFraction, AdaptiveLayout.ClampListFraction(0));
    }
}

public class ReadingTextSizeTests
{
    [Fact]
    public void Sizes_grow_from_small_to_larger()
    {
        Assert.Equal(13, ReadingTextSize.Small.FontSize());
        Assert.Equal(14, ReadingTextSize.Normal.FontSize());
        Assert.Equal(16, ReadingTextSize.Large.FontSize());
        Assert.Equal(18, ReadingTextSize.Larger.FontSize());
    }

    [Fact]
    public void Steps_stop_at_the_ends()
    {
        Assert.Equal(ReadingTextSize.Large, ReadingTextSize.Normal.Step(1));
        Assert.Equal(ReadingTextSize.Larger, ReadingTextSize.Larger.Step(1));
        Assert.Equal(ReadingTextSize.Small, ReadingTextSize.Small.Step(-1));
    }
}
