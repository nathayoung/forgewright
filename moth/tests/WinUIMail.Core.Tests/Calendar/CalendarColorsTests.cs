using WinUIMail.Core.Calendar;

namespace WinUIMail.Core.Tests.Calendar;

public class CalendarColorsTests
{
    private static readonly Guid Work = Guid.NewGuid();

    private static CalendarInfo Cal(long id, bool main = false, string? color = "#111111", string? custom = null) =>
        new() { Id = id, AccountId = Work, RemoteId = $"{id}", Name = $"{id}", IsDefault = main, Color = color, CustomColor = custom };

    [Fact]
    public void Only_the_main_calendar_takes_the_accounts_color()
    {
        var colors = CalendarColors.Assign([Cal(1, main: true), Cal(2, color: "#222222")], _ => "#0078D4", matchAccounts: true);
        Assert.Equal("#0078D4", colors[1]);
        Assert.Equal("#222222", colors[2]);
    }

    [Fact]
    public void Turned_off_calendars_get_their_earlier_colors_back()
    {
        var colors = CalendarColors.Assign([Cal(1, main: true, custom: "#ABCDEF"), Cal(2, main: true)], _ => "#0078D4", matchAccounts: false);
        Assert.Equal("#ABCDEF", colors[1]);
        Assert.Equal("#111111", colors[2]);
    }

    [Fact]
    public void An_account_without_a_color_yet_leaves_its_calendar_alone() =>
        Assert.Equal("#111111", CalendarColors.Assign([Cal(1, main: true)], _ => null, matchAccounts: true)[1]);

    [Fact]
    public void Calendars_without_a_color_get_different_ones_and_the_switch_does_not_change_them()
    {
        CalendarInfo[] calendars = [Cal(1, main: true, color: null), Cal(2, color: null), Cal(3, color: null)];
        var off = CalendarColors.Assign(calendars, _ => "#0078D4", matchAccounts: false);
        var on = CalendarColors.Assign(calendars, _ => "#0078D4", matchAccounts: true);
        Assert.Equal(3, off.Values.Distinct().Count());
        Assert.Equal((off[2], off[3]), (on[2], on[3]));
    }
}
