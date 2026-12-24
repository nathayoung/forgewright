using Moth.Core.Appearance;

namespace Moth.Services;

// Settings > Notifications and background: new-mail alerts, running in the background, how often mail is checked,
// the buttons on notifications, and quiet hours.
public sealed partial class AppSettings
{
    private const string NewMailAlertsKey = "NewMailAlerts";

    /// <summary>Whether new mail in an Inbox shows a Windows notification. On unless turned off.</summary>
    public bool NewMailAlerts
    {
        get => _values[NewMailAlertsKey] is not bool b || b;
        set => _values[NewMailAlertsKey] = value;
    }

    private const string RunInBackgroundKey = "RunInBackground";

    /// <summary>
    /// Whether closing the window keeps Moth running in the background (icon by the clock), so new-mail alerts,
    /// reminders and Send later keep working. On unless turned off.
    /// </summary>
    public bool RunInBackground
    {
        get => _values[RunInBackgroundKey] is not bool b || b;
        set => _values[RunInBackgroundKey] = value;
    }

    private const string BackgroundNoticeShownKey = "BackgroundNoticeShown";

    /// <summary>True once Moth has said (the first time the window was closed) that it keeps running.</summary>
    public bool BackgroundNoticeShown
    {
        get => _values[BackgroundNoticeShownKey] is true;
        set => _values[BackgroundNoticeShownKey] = value;
    }

    private const string TaskbarBadgeKey = "TaskbarBadge";

    /// <summary>Raised after <see cref="TaskbarBadge"/> changes.</summary>
    public event EventHandler? TaskbarBadgeChanged;

    /// <summary>Whether the taskbar icon shows how many unread messages the inboxes hold. On unless turned off.</summary>
    public bool TaskbarBadge
    {
        get => _values[TaskbarBadgeKey] is not bool b || b;
        set
        {
            if (value == TaskbarBadge) return;
            _values[TaskbarBadgeKey] = value;
            TaskbarBadgeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Raised after <see cref="LiveInbox"/> or <see cref="SyncIntervalMinutes"/> changes.</summary>
    public event EventHandler? MailCheckingChanged;

    private const string LiveInboxKey = "LiveInbox";

    /// <summary>
    /// Whether Moth keeps a live connection to each Inbox (IMAP IDLE) so new mail arrives and notifies within
    /// seconds. On unless turned off.
    /// </summary>
    public bool LiveInbox
    {
        get => _values[LiveInboxKey] is not bool b || b;
        set
        {
            if (value == LiveInbox) return;
            _values[LiveInboxKey] = value;
            MailCheckingChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private const string SyncIntervalKey = "SyncIntervalMinutes";

    /// <summary>The choices for <see cref="SyncIntervalMinutes"/>, in Settings order; 0 = only when Sync is pressed.</summary>
    public static IReadOnlyList<int> SyncIntervalChoices { get; } = [0, 1, 2, 5, 10, 15, 30, 60];

    /// <summary>Minutes between checks of every folder of every account; 0 = only when Sync is pressed. 5 unless changed.</summary>
    public int SyncIntervalMinutes
    {
        get => _values[SyncIntervalKey] is int i && SyncIntervalChoices.Contains(i) ? i : 5;
        set
        {
            if (value == SyncIntervalMinutes || !SyncIntervalChoices.Contains(value)) return;
            _values[SyncIntervalKey] = value;
            MailCheckingChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public static IReadOnlyList<int> MailDownloadChoices { get; } = [100, 250, 500, 1000, 2500, 5000];

    /// <summary>How many of the newest messages a folder's first download fetches. 500 unless changed.</summary>
    public int MailDownloadCount
    {
        get => Choice("MailDownloadCount", MailDownloadChoices, 500);
        set { if (SetChoice("MailDownloadCount", MailDownloadChoices, 500, value)) ApplyToCore(); }
    }

    /// <summary>Whether the text of the newest Inbox mail is downloaded in the background, so it opens at once. On unless turned off.</summary>
    public bool DownloadAhead
    {
        get => _values["DownloadAhead"] is not false;
        set => SetFlag("DownloadAhead", true, value, null);
    }

    /// <summary>Whether Windows says this connection is paid for by use, or limited (such as a phone's hotspot).</summary>
    public static bool IsConnectionMetered()
    {
        try
        {
            return Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile()?.GetConnectionCost().NetworkCostType
                is Windows.Networking.Connectivity.NetworkCostType.Fixed or Windows.Networking.Connectivity.NetworkCostType.Variable;
        }
        catch (Exception)
        {
            return false; // Windows can't tell
        }
    }

    /// <summary>The buttons on new-mail notifications, in order (ids from Core's NotificationButtons).</summary>
    public IReadOnlyList<string> MailNotificationButtons
    {
        get => Core.Appearance.NotificationButtons.Load(_values["MailNotificationButtons"] as string,
            Core.Appearance.NotificationButtons.Mail, Core.Appearance.NotificationButtons.MailDefault);
        set => _values["MailNotificationButtons"] = Core.Appearance.NotificationButtons.Save(value);
    }

    /// <summary>The buttons on event reminders, in order.</summary>
    public IReadOnlyList<string> ReminderNotificationButtons
    {
        get => Core.Appearance.NotificationButtons.Load(_values["ReminderNotificationButtons"] as string,
            Core.Appearance.NotificationButtons.Reminder, Core.Appearance.NotificationButtons.ReminderDefault);
        set => _values["ReminderNotificationButtons"] = Core.Appearance.NotificationButtons.Save(value);
    }

    /// <summary>Every half hour of the day, in minutes after midnight.</summary>
    public static IReadOnlyList<int> QuietTimeChoices { get; } = [.. Enumerable.Range(0, 48).Select(i => i * 30)];

    /// <summary>Whether mail and package notifications stay silent at some times. Off unless turned on.</summary>
    public bool QuietHoursOn
    {
        get => _values["QuietHours"] is true;
        set => _values["QuietHours"] = value;
    }

    public int QuietFrom
    {
        get => Choice("QuietFrom", QuietTimeChoices, QuietHours.DefaultStart);
        set => SetChoice("QuietFrom", QuietTimeChoices, QuietHours.DefaultStart, value);
    }

    public int QuietUntil
    {
        get => Choice("QuietUntil", QuietTimeChoices, QuietHours.DefaultEnd);
        set => SetChoice("QuietUntil", QuietTimeChoices, QuietHours.DefaultEnd, value);
    }

    public bool QuietWeekends
    {
        get => _values["QuietWeekends"] is true;
        set => _values["QuietWeekends"] = value;
    }

    /// <summary>True while mail and package notifications should stay silent.</summary>
    public bool IsQuietNow => QuietHoursOn && new QuietHours(QuietFrom, QuietUntil, QuietWeekends).IsQuiet(DateTime.Now);
}
