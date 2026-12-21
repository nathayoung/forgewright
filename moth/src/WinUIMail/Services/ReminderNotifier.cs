using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using WinUIMail.Core.Appearance;
using WinUIMail.Core.Calendar;

namespace WinUIMail.Services;

/// <summary>
/// Shows a Windows notification when an event's reminder comes due, while Moth is open.
/// Clicking the notification brings Moth to the front on that day in the calendar; its buttons are picked in Settings.
/// </summary>
public sealed class ReminderNotifier(CalendarReminders reminders, AppSettings settings)
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(30);
    private bool _started;

    /// <summary>Kept here because a timer nothing refers to is collected and stops.</summary>
    private DispatcherQueueTimer? _timer;

    /// <summary>Notification arguments of a reminder's buttons.</summary>
    public const string ActionArgument = "reminderAction";
    private const string EventArgument = "event";
    private const string StartArgument = "start";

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
        _timer = dispatcher.CreateTimer();
        _timer.Interval = CheckInterval;
        _timer.Tick += async (_, _) => await CheckAsync();
        _timer.Start();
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

    /// <summary>A click on Snooze or Dismiss (Windows opens the Join link by itself).</summary>
    public void Act(string action, IDictionary<string, string> arguments)
    {
        if (!arguments.TryGetValue(EventArgument, out var id) || !long.TryParse(id, CultureInfo.InvariantCulture, out var eventId) ||
            !arguments.TryGetValue(StartArgument, out var at) || !long.TryParse(at, CultureInfo.InvariantCulture, out var ticks)) return;
        var start = new DateTimeOffset(ticks, TimeSpan.Zero);
        if (action == NotificationButtons.SnoozeFive) reminders.Snooze(eventId, start, DateTimeOffset.UtcNow.AddMinutes(5));
        else if (action == NotificationButtons.SnoozeStart) reminders.Snooze(eventId, start, start);
    }

    private void Show(DueReminder reminder)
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
        foreach (var action in settings.ReminderNotificationButtons)
        {
            var button = new AppNotificationButton(action == NotificationButtons.SnoozeStart
                ? "When it starts"
                : NotificationButtons.Reminder.First(b => b.Id == action).Label);
            if (action == NotificationButtons.Join)
            {
                if (!Uri.TryCreate(e.OnlineMeetingUrl, UriKind.Absolute, out var link) || link.Scheme != Uri.UriSchemeHttps) continue;
                // The builder puts the link in the notification's XML as it is, and fails on a bare & or '.
                button.SetInvokeUri(new Uri(link.AbsoluteUri.Replace("&", "&amp;").Replace("'", "%27")));
            }
            else
            {
                if (action == NotificationButtons.SnoozeStart && reminder.StartsAt <= DateTimeOffset.UtcNow) continue;
                button.AddArgument(ActionArgument, action)
                    .AddArgument(EventArgument, e.Id.ToString(CultureInfo.InvariantCulture))
                    .AddArgument(StartArgument, reminder.StartsAt.UtcTicks.ToString(CultureInfo.InvariantCulture));
            }
            builder.AddButton(button);
        }
        AppNotificationManager.Default.Show(builder.BuildNotification());
    }

    /// <summary>A click on any Moth notification (arrives on a background thread): handled on the UI thread.</summary>
    private static void OnNotificationInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        if (App.MainWindow is not { } window) return;
        var arguments = new Dictionary<string, string>(args.Arguments);
        var typed = args.UserInput.TryGetValue(MailNotifier.ReplyInput, out var reply) ? reply : null;
        window.DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                await App.HandleNotificationAsync(arguments, typed);
            }
            catch (Exception ex)
            {
                CrashReporter.Report(ex, "Notification click");
            }
        });
    }
}
