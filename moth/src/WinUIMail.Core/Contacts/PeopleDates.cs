namespace WinUIMail.Core.Contacts;

/// <summary>Birthdays and "how long ago" in the words the People page uses.</summary>
public static class PeopleDates
{
    /// <summary>The next time a birthday comes round, today included. February 29 is on the 28th in other years.</summary>
    public static DateOnly NextBirthday(DateOnly birthday, DateOnly today)
    {
        DateOnly In(int year) => new(year, birthday.Month, Math.Min(birthday.Day, DateTime.DaysInMonth(year, birthday.Month)));
        var thisYear = In(today.Year);
        return thisYear >= today ? thisYear : In(today.Year + 1);
    }

    /// <summary>"Today", "Tomorrow", a weekday within the week, or "In 9 days".</summary>
    public static string When(DateOnly day, DateOnly today) => (day.DayNumber - today.DayNumber) switch
    {
        <= 0 => "Today",
        1 => "Tomorrow",
        < 7 => day.ToString("dddd"),
        var n => $"In {n} days",
    };

    /// <summary>"today", "yesterday", "3 days ago", "2 months ago", "a year ago".</summary>
    public static string Ago(DateOnly day, DateOnly today)
    {
        var days = today.DayNumber - day.DayNumber;
        return days switch
        {
            <= 0 => "today",
            1 => "yesterday",
            < 14 => $"{days} days ago",
            < 60 => $"{days / 7} weeks ago",
            < 365 => $"{days / 30} months ago",
            < 730 => "a year ago",
            _ => $"{days / 365} years ago",
        };
    }
}
