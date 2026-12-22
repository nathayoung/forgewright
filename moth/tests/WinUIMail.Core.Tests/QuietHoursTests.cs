using WinUIMail.Core.Appearance;

namespace WinUIMail.Core.Tests;

public class QuietHoursTests
{
    [Theory]
    [InlineData("2026-12-21 23:00", true)]
    [InlineData("2026-12-22 06:59", true)]
    [InlineData("2026-12-22 07:00", false)]
    [InlineData("2026-12-21 21:59", false)]
    [InlineData("2026-12-26 12:00", false)] // a Saturday
    public void Quiet_hours_can_cross_midnight(string at, bool quiet) =>
        Assert.Equal(quiet, new QuietHours(22 * 60, 7 * 60, false).IsQuiet(At(at)));

    [Fact]
    public void Quiet_hours_within_a_day_none_at_all_and_weekends()
    {
        var lunch = new QuietHours(12 * 60, 13 * 60, false);
        Assert.True(lunch.IsQuiet(At("2026-12-21 12:30")));
        Assert.False(lunch.IsQuiet(At("2026-12-21 13:00")));
        var none = new QuietHours(480, 480, false);
        Assert.False(none.IsQuiet(At("2026-12-21 08:00")));
        var weekends = none with { Weekends = true };
        Assert.True(weekends.IsQuiet(At("2026-12-26 12:00")));
        Assert.True(weekends.IsQuiet(At("2026-12-27 12:00")));
        Assert.False(weekends.IsQuiet(At("2026-12-28 12:00")));
        Assert.False(none.IsQuiet(At("2026-12-27 12:00")));
    }

    private static DateTime At(string text) => DateTime.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
}
