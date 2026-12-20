using WinUIMail.Core.Calendar;

namespace WinUIMail.Core.Tests.Calendar;

public class WeekSpanLayoutTests
{
    [Fact]
    public void Non_overlapping_spans_share_the_top_lane()
    {
        var placed = WeekSpanLayout.Place([("a", 0, 2), ("b", 3, 6)]);
        Assert.All(placed, p => Assert.Equal(0, p.Lane));
    }

    [Fact]
    public void Overlapping_spans_stack_and_longer_goes_first()
    {
        var placed = WeekSpanLayout.Place([("short", 1, 2), ("long", 1, 5), ("later", 3, 4)])
            .ToDictionary(p => p.Item);
        Assert.Equal(0, placed["long"].Lane);
        Assert.Equal(1, placed["short"].Lane);
        // "short" ends on column 2, so lane 1 is free again from column 3.
        Assert.Equal(1, placed["later"].Lane);
    }

    [Fact]
    public void Touching_spans_do_not_share_a_lane()
    {
        var placed = WeekSpanLayout.Place([("a", 0, 3), ("b", 3, 5)]).ToDictionary(p => p.Item);
        Assert.Equal(0, placed["a"].Lane);
        Assert.Equal(1, placed["b"].Lane);
    }
}
