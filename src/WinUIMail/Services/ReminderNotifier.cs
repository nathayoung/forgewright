using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using WinUIMail.Core.Calendar;

namespace WinUIMail.Services;

/// <summary>
/// Shows a Windows notification when an event's reminder comes due, while Moth is open.
/// Clicking the notification brings Moth to the front on that day in the calendar.
/// </summary>
public sealed class ReminderNotifier(CalendarReminders reminders, AppSettings settings)
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(30);
    private bool _started;

    /// <summary>
    /// Hooks up notification clicks and registers Moth with Windows notifications. Call once,
    /// early in OnLaunched (Windows wants this before the app reads how it was launched).
    /// </summary>
    public static void Register()
    {
        try
        {
            AppNotificationManager.Default.NotificationInvoked += OnNotificationInvoked;
            AppNotificationManager.Default.Register();
        }
        catch (Exception ex)
        {
            // Notifications are a nice-to-have; never let them stop Moth from starting.
            CrashReporter.Report(ex, "Registering notifications");
        }
    }

    /// <summary>Starts checking for due reminders every half minute on the UI thread.</summary>
    public void Start(DispatcherQueue dispatcher)
    {
        if (_started) return;
        _started = true;
        var timer = dispatcher.CreateTimer();
        timer.Interval = CheckInterval;
        timer.Tick += async (_, _) => await CheckAsync();
        timer.Start();
        _ = CheckAsync();
    }

    private bool _checking;

    private async Task CheckAsync()
    {
        if (_checking) return;
        _checking = true;
        try
        {
            // Always ask, so turning reminders back on doesn't bring back old ones.
            var due = await reminders.GetDueAsync();
            if (!settings.CalendarReminders || !AppNotificationManager.IsSupported()) return;
            foreach (var reminder in due) Show(reminder);
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Checking reminders");
        }
        finally
        {
            _checking = false;
        }
    }

    private static void Show(DueReminder reminder)
    {
        var e = reminder.Event;
        var title = string.IsNullOrWhiteSpace(e.Title) ? "(No title)" : e.Title;
        var when = e.IsAllDay
            ? $"All day, {e.StartDate.ToString("ddd, MMM d", CultureInfo.CurrentCulture)}"
            : $"{e.StartUtc.ToLocalTime():t} – {e.EndUtc.ToLocalTime():t}";
        var day = e.IsAllDay ? e.StartDate : DateOnly.FromDateTime(e.StartUtc.LocalDateTime);

        var builder = new AppNotificationBuilder()
            .AddArgument("calendarDay", day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            .AddText(title)
            .AddText(string.IsNullOrWhiteSpace(e.Location) ? when : $"{when} · {e.Location}");
        AppNotificationManager.Default.Show(builder.BuildNotification());
    }

    /// <summary>A click on a reminder or a package notification (arrives on a background thread).</summary>
    private static void OnNotificationInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        if (App.MainWindow is not { } window) return;
        if (args.Arguments.ContainsKey(PackageNotifier.Argument))
        {
            window.DispatcherQueue.TryEnqueue(window.ShowPackages);
            return;
        }

        DateOnly? day = args.Arguments.TryGetValue("calendarDay", out var text) &&
                        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : null;
        window.DispatcherQueue.TryEnqueue(() => window.ShowCalendar(day));
    }
}
