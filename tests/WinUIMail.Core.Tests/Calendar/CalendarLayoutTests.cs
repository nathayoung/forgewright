using System.Globalization;
using WinUIMail.Core.Calendar;

namespace WinUIMail.Core.Tests.Calendar;

public class CalendarLayoutTests
{
    [Fact]
    public void Chosen_view_is_kept_when_it_fits()
    {
        Assert.Equal(CalendarViewMode.Month, CalendarLayout.Effective(CalendarViewMode.Month, 900, 600));
        Assert.Equal(CalendarViewMode.Week, CalendarLayout.Effective(CalendarViewMode.Week, 900, 600));
        Assert.Equal(CalendarViewMode.Agenda, CalendarLayout.Effective(CalendarViewMode.Agenda, 900, 600));
    }

    [Fact]
    public void Month_too_short_falls_back_to_week()
    {
        Assert.Equal(CalendarViewMode.Week, CalendarLayout.Effective(CalendarViewMode.Month, 900, 180));
    }

    [Fact]
    public void Narrow_space_falls_back_to_agenda()
    {
        Assert.Equal(CalendarViewMode.Agenda, CalendarLayout.Effective(CalendarViewMode.Month, 300, 600));
        Assert.Equal(CalendarViewMode.Agenda, CalendarLayout.Effective(CalendarViewMode.Week, 500, 600));
    }

    [Fact]
    public void Unmeasured_space_keeps_the_choice()
    {
        Assert.Equal(CalendarViewMode.Month, CalendarLayout.Effective(CalendarViewMode.Month, 0, 0));
    }

    [Theory]
    [InlineData(40, 0)]   // only the day number: dots
    [InlineData(70, 1)]
    [InlineData(110, 3)]
    [InlineData(1000, CalendarLayout.MaxLines)]
    public void Month_cells_list_as_many_lines_as_fit(double height, int lines)
    {
        Assert.Equal(lines, CalendarLayout.LinesThatFit(height));
    }

    [Fact]
    public void Week_starts_on_the_chosen_first_day()
    {
        var wednesday = new DateOnly(2026, 12, 16);
        Assert.Equal(new DateOnly(2026, 12, 13), CalendarLayout.WeekStart(wednesday, DayOfWeek.Sunday));
        Assert.Equal(new DateOnly(2026, 12, 14), CalendarLayout.WeekStart(wednesday, DayOfWeek.Monday));
        Assert.Equal(new DateOnly(2026, 12, 13), CalendarLayout.WeekStart(new DateOnly(2026, 12, 13), DayOfWeek.Sunday));
    }

    [Fact]
    public void Week_titles_name_both_ends()
    {
        var c = CultureInfo.GetCultureInfo("en-US");
        Assert.Equal("December 13 – 19, 2026", CalendarLayout.WeekTitle(new DateOnly(2026, 12, 13), c));
        Assert.Equal("Nov 29 – Dec 5, 2026", CalendarLayout.WeekTitle(new DateOnly(2026, 11, 29), c));
        Assert.Equal("Dec 27, 2026 – Jan 2, 2027", CalendarLayout.WeekTitle(new DateOnly(2026, 12, 27), c));
    }

    [Fact]
    public void Brief_titles_fit_narrow_windows()
    {
        var c = CultureInfo.GetCultureInfo("en-US");
        Assert.Equal("Dec 13 – 19", CalendarLayout.WeekTitle(new DateOnly(2026, 12, 13), c, brief: true));
        Assert.Equal("Dec 27 – Jan 2", CalendarLayout.WeekTitle(new DateOnly(2026, 12, 27), c, brief: true));
        Assert.Equal("Dec 2026", CalendarLayout.MonthTitle(new DateOnly(2026, 12, 1), c, brief: true));
        Assert.Equal("December 2026", CalendarLayout.MonthTitle(new DateOnly(2026, 12, 1), c));
    }

    [Fact]
    public void Thin_month_columns_switch_away_from_month()
    {
        // 520 wide: 74 px per day, too thin for readable event names.
        Assert.Equal(CalendarViewMode.Agenda, CalendarLayout.Effective(CalendarViewMode.Month, 520, 600));
        Assert.Equal(CalendarViewMode.Month, CalendarLayout.Effective(CalendarViewMode.Month, 600, 600));
    }
}
