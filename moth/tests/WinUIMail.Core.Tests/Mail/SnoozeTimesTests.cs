using WinUIMail.Core.Mail;

namespace WinUIMail.Core.Tests.Mail;

public class SnoozeTimesTests
{
    [Fact]
    public void Later_today_rounds_up_and_rolls_to_tomorrow_late_in_the_day()
    {
        Assert.Equal(new DateTime(2026, 12, 21, 14, 0, 0), SnoozeTimes.LaterToday(new DateTime(2026, 12, 21, 10, 30, 0)));
        Assert.Equal(new DateTime(2026, 12, 22, 8, 0, 0), SnoozeTimes.LaterToday(new DateTime(2026, 12, 21, 19, 0, 0)));
    }

    [Fact]
    public void Weekend_and_next_week()
    {
        var monday = new DateTime(2026, 12, 21, 10, 0, 0); // a Monday
        Assert.Equal(new DateTime(2026, 12, 26, 9, 0, 0), SnoozeTimes.ThisWeekend(monday));
        Assert.Equal(new DateTime(2026, 12, 28, 8, 0, 0), SnoozeTimes.NextWeek(monday));
        var saturday = new DateTime(2026, 12, 26, 10, 0, 0);
        Assert.Equal(new DateTime(2027, 1, 2, 9, 0, 0), SnoozeTimes.ThisWeekend(saturday));
        Assert.Equal(new DateTime(2026, 12, 22, 8, 0, 0), SnoozeTimes.Tomorrow(monday));
    }
}
