using Microsoft.UI.Xaml;
using Windows.Foundation.Collections;
using Windows.Storage;
using WinUIMail.Core.Appearance;
using WinUIMail.Core.Calendar;

namespace WinUIMail.Services;

/// <summary>
/// The person's display choices (theme, reading pane, list density, account colors, window size), saved in the app's
/// Windows settings store (ApplicationData.LocalSettings), so they survive restarts and updates.
/// Removing the app removes them. Change events fire on the UI thread that made the change.
/// </summary>
public sealed partial class AppSettings
{
    private const string ThemeKey = "Theme";
    private const string ReadingPaneKey = "ReadingPane";
    private const string AccountColorPrefix = "AccountColor.";
    private const string AccountCollapsedPrefix = "AccountCollapsed.";
    private const string CalendarRemindersKey = "CalendarReminders";
    private const string MarkReadKey = "MarkReadOnOpen"; // old on/off switch, read once to carry it over
    private const string MarkReadModeKey = "MarkReadMode";
    private const string ReadingTextSizeKey = "ReadingTextSize";
    private const string MessageRendererKey = "MessageRenderer";
    private const string ListDensityKey = "MessageListDensity";
    private const string ListWidthKey = "MessageListWidth";
    private const string ListFractionKey = "MessageListFraction";
    private const string CalendarViewKey = "CalendarView";
    private const string FolderPaneOpenKey = "FolderPaneOpen";
    private const string WindowWidthKey = "WindowWidth";
    private const string WindowHeightKey = "WindowHeight";
    private const string WindowMaximizedKey = "WindowMaximized";
    private const string PackageTrackingKey = "PackageTracking";
    private const string PackageAutoFindKey = "PackageAutoFind";
    private const string PackageNotificationsKey = "PackageNotifications";
    private const string SignaturePrefix = "Signature.";
    private const string SignatureOnRepliesKey = "SignatureOnReplies";
    private const string UndoSendKey = "UndoSendSeconds";
    private const string ConversationViewKey = "ConversationView";
    private const string NewMailAlertsKey = "NewMailAlerts";
    private const string RunInBackgroundKey = "RunInBackground";
    private const string BackgroundNoticeShownKey = "BackgroundNoticeShown";
    private const string TaskbarBadgeKey = "TaskbarBadge";
    private const string SwipeEnabledKey = "SwipeEnabled";
    private const string MatchCalendarColorsKey = "MatchCalendarColors";
    private const string LiveInboxKey = "LiveInbox";
    private const string SyncIntervalKey = "SyncIntervalMinutes";
    private const string SwipeRightKey = "SwipeRight";
    private const string SwipeLeftKey = "SwipeLeft";

    private readonly IPropertySet _values = ApplicationData.Current.LocalSettings.Values;

    /// <summary>Raised after <see cref="ReadingPane"/> changes.</summary>
    public event EventHandler? ReadingPaneChanged;

    /// <summary>Raised after <see cref="ReadingTextSize"/> changes.</summary>
    public event EventHandler? ReadingTextSizeChanged;

    /// <summary>Raised after <see cref="ListDensity"/> changes.</summary>
    public event EventHandler? ListDensityChanged;

    /// <summary>Raised after <see cref="PackageTracking"/> or <see cref="PackageAutoFind"/> changes.</summary>
    public event EventHandler? PackageTrackingChanged;

    /// <summary>Raised after <see cref="ConversationView"/> changes.</summary>
    public event EventHandler? ConversationViewChanged;

    /// <summary>Raised after <see cref="TaskbarBadge"/> changes.</summary>
    public event EventHandler? TaskbarBadgeChanged;

    /// <summary>Raised after <see cref="LiveInbox"/> or <see cref="SyncIntervalMinutes"/> changes.</summary>
    public event EventHandler? MailCheckingChanged;

    /// <summary>The choices for <see cref="SyncIntervalMinutes"/>, in Settings order; 0 = only when Sync is pressed.</summary>
    public static IReadOnlyList<int> SyncIntervalChoices { get; } = [0, 1, 2, 5, 10, 15, 30, 60];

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

    // ----- Numbers that used to be built in, now chosen in Settings. Each has its choices (in Settings order) and a
    // default; an unknown saved value falls back to the default.

    public static IReadOnlyList<int> SnoozeMorningChoices { get; } = [5, 6, 7, 8, 9, 10, 11, 12];
    public static IReadOnlyList<int> SnoozeWeekendChoices { get; } = [6, 7, 8, 9, 10, 11, 12];
    public static IReadOnlyList<int> SnoozeLaterChoices { get; } = [1, 2, 3, 4, 6];
    public static IReadOnlyList<int> MailDownloadChoices { get; } = [100, 250, 500, 1000, 2500, 5000];
    public static IReadOnlyList<int> CalendarSyncChoices { get; } = [0, 5, 10, 15, 30, 60];
    public static IReadOnlyList<int> EventLengthChoices { get; } = [15, 30, 45, 60, 90, 120];
    public static IReadOnlyList<int> EventStartChoices { get; } = [6, 7, 8, 9, 10, 11, 12, 13];
    public static IReadOnlyList<int> PackageStaleChoices { get; } = [7, 14, 21, 30, 60];
    public static IReadOnlyList<int> PackageLookBackChoices { get; } = [7, 14, 30, 60, 90];

    private int Choice(string key, IReadOnlyList<int> choices, int fallback) =>
        _values[key] is int i && choices.Contains(i) ? i : fallback;

    private bool SetChoice(string key, IReadOnlyList<int> choices, int fallback, int value)
    {
        if (!choices.Contains(value) || Choice(key, choices, fallback) == value) return false;
        _values[key] = value;
        return true;
    }

    /// <summary>Hour "Tomorrow" and "Next week" snoozes come back. 8 (AM) unless changed.</summary>
    public int SnoozeMorningHour
    {
        get => Choice("SnoozeMorningHour", SnoozeMorningChoices, 8);
        set { if (SetChoice("SnoozeMorningHour", SnoozeMorningChoices, 8, value)) ApplyToCore(); }
    }

    /// <summary>Hour on Saturday that "This weekend" snoozes come back. 9 (AM) unless changed.</summary>
    public int SnoozeWeekendHour
    {
        get => Choice("SnoozeWeekendHour", SnoozeWeekendChoices, 9);
        set { if (SetChoice("SnoozeWeekendHour", SnoozeWeekendChoices, 9, value)) ApplyToCore(); }
    }

    /// <summary>Hours a "Later today" snooze waits. 3 unless changed.</summary>
    public int SnoozeLaterHours
    {
        get => Choice("SnoozeLaterHours", SnoozeLaterChoices, 3);
        set { if (SetChoice("SnoozeLaterHours", SnoozeLaterChoices, 3, value)) ApplyToCore(); }
    }

    /// <summary>How many of the newest messages a folder's first download fetches. 500 unless changed.</summary>
    public int MailDownloadCount
    {
        get => Choice("MailDownloadCount", MailDownloadChoices, 500);
        set { if (SetChoice("MailDownloadCount", MailDownloadChoices, 500, value)) ApplyToCore(); }
    }

    /// <summary>Minutes between calendar checks; 0 = only when Refresh is pressed. 10 unless changed.</summary>
    public int CalendarSyncMinutes
    {
        get => Choice("CalendarSyncMinutes", CalendarSyncChoices, 10);
        set { if (SetChoice("CalendarSyncMinutes", CalendarSyncChoices, 10, value)) CalendarCheckingChanged?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>Raised after <see cref="CalendarSyncMinutes"/> changes.</summary>
    public event EventHandler? CalendarCheckingChanged;

    /// <summary>How long a new calendar event lasts at first. 60 minutes unless changed.</summary>
    public int EventLengthMinutes
    {
        get => Choice("EventLengthMinutes", EventLengthChoices, 60);
        set => SetChoice("EventLengthMinutes", EventLengthChoices, 60, value);
    }

    /// <summary>Hour a new event starts at when made on a day other than today. 9 (AM) unless changed.</summary>
    public int EventStartHour
    {
        get => Choice("EventStartHour", EventStartChoices, 9);
        set => SetChoice("EventStartHour", EventStartChoices, 9, value);
    }

    /// <summary>Days without news before a package moves from "On the way" to the older list. 21 unless changed.</summary>
    public int PackageStaleDays
    {
        get => Choice("PackageStaleDays", PackageStaleChoices, 21);
        set { if (SetChoice("PackageStaleDays", PackageStaleChoices, 21, value)) PackageTrackingChanged?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>How many days back the package finder reads shipping emails. 30 unless changed.</summary>
    public int PackageLookBackDays
    {
        get => Choice("PackageLookBackDays", PackageLookBackChoices, 30);
        set { if (SetChoice("PackageLookBackDays", PackageLookBackChoices, 30, value)) ApplyToCore(); }
    }

    /// <summary>The mail download settings, shared with the mail service so a change takes effect at once.</summary>
    public WinUIMail.Core.Sync.SyncOptions SyncOptions { get; } = new();

    /// <summary>Hands the chosen numbers to the parts of Moth that use them. Called at startup and after each change.</summary>
    public void ApplyToCore()
    {
        WinUIMail.Core.Mail.SnoozeTimes.MorningHour = SnoozeMorningHour;
        WinUIMail.Core.Mail.SnoozeTimes.WeekendHour = SnoozeWeekendHour;
        WinUIMail.Core.Mail.SnoozeTimes.LaterTodayHours = SnoozeLaterHours;
        WinUIMail.Core.Shipping.PackageTracker.LookBack = TimeSpan.FromDays(PackageLookBackDays);
        SyncOptions.InitialMessageWindow = MailDownloadCount;
    }

    /// <summary>Raised after <see cref="SwipeEnabled"/>, <see cref="SwipeRight"/> or <see cref="SwipeLeft"/> changes.</summary>
    public event EventHandler? SwipeChanged;

    /// <summary>Whether a message can be swiped (touch or pen) for a quick action. On unless turned off.</summary>
    public bool SwipeEnabled
    {
        get => _values[SwipeEnabledKey] is not bool b || b;
        set
        {
            if (value == SwipeEnabled) return;
            _values[SwipeEnabledKey] = value;
            SwipeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>What swiping a message to the right does. Archive unless changed.</summary>
    public SwipeAction SwipeRight
    {
        get => _values[SwipeRightKey] is int i && Enum.IsDefined((SwipeAction)i) ? (SwipeAction)i : SwipeAction.Archive;
        set
        {
            if (value == SwipeRight) return;
            _values[SwipeRightKey] = (int)value;
            SwipeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>What swiping a message to the left does. Delete unless changed.</summary>
    public SwipeAction SwipeLeft
    {
        get => _values[SwipeLeftKey] is int i && Enum.IsDefined((SwipeAction)i) ? (SwipeAction)i : SwipeAction.Delete;
        set
        {
            if (value == SwipeLeft) return;
            _values[SwipeLeftKey] = (int)value;
            SwipeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Whether an account's main calendar is drawn in the account's color. On unless turned off.</summary>
    public bool MatchCalendarColors
    {
        get => _values[MatchCalendarColorsKey] is not bool b || b;
        set
        {
            if (value == MatchCalendarColors) return;
            _values[MatchCalendarColorsKey] = value;
            MatchCalendarColorsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Raised after <see cref="MatchCalendarColors"/> changes.</summary>
    public event EventHandler? MatchCalendarColorsChanged;

    /// <summary>Raised with the account's id after its color changes.</summary>
    public event EventHandler<Guid>? AccountColorChanged;

    public ReadingPanePosition ReadingPane
    {
        get => _values[ReadingPaneKey] is int i && Enum.IsDefined((ReadingPanePosition)i) ? (ReadingPanePosition)i : ReadingPanePosition.Right;
        set
        {
            if (value == ReadingPane) return;
            _values[ReadingPaneKey] = (int)value;
            ReadingPaneChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Text size of the open message.</summary>
    public ReadingTextSize ReadingTextSize
    {
        get => _values[ReadingTextSizeKey] is int i && Enum.IsDefined((ReadingTextSize)i) ? (ReadingTextSize)i : ReadingTextSize.Normal;
        set
        {
            if (value == ReadingTextSize) return;
            _values[ReadingTextSizeKey] = (int)value;
            ReadingTextSizeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Raised after <see cref="MessageRenderer"/> changes.</summary>
    public event EventHandler? MessageRendererChanged;

    /// <summary>How HTML email is drawn: Moth's own native drawing (the default) or the Edge engine (WebView2).</summary>
    public MessageRenderer MessageRenderer
    {
        get => _values[MessageRendererKey] is int i && Enum.IsDefined((MessageRenderer)i) ? (MessageRenderer)i : MessageRenderer.Native;
        set
        {
            if (value == MessageRenderer) return;
            _values[MessageRendererKey] = (int)value;
            MessageRendererChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The choices for <see cref="WebViewMaxKb"/>, in Settings order. WebView2 takes at most about 2 MB this way.</summary>
    public static IReadOnlyList<int> WebViewMaxKbChoices { get; } = [500, 1000, 1500, 1900];

    /// <summary>
    /// Largest formatted message (in KB, 1 KB = 1,000 characters) the Edge engine shows; bigger ones are drawn by Moth.
    /// 1,500 unless changed.
    /// </summary>
    public int WebViewMaxKb
    {
        get => Choice("WebViewMaxKb", WebViewMaxKbChoices, 1500);
        set { if (SetChoice("WebViewMaxKb", WebViewMaxKbChoices, 1500, value)) MessageRendererChanged?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>When an opened message becomes read. Defaults to "when opened", or "never" if the old switch was off.</summary>
    public MarkReadMode MarkRead
    {
        get => _values[MarkReadModeKey] is int i && Enum.IsDefined((MarkReadMode)i)
            ? (MarkReadMode)i
            : MarkReadModes.FromOldSwitch(_values[MarkReadKey] as bool?);
        set => _values[MarkReadModeKey] = (int)value;
    }

    /// <summary>Comfortable (picture and preview) or compact message list rows.</summary>
    public MessageListDensity ListDensity
    {
        get => _values[ListDensityKey] is int i && Enum.IsDefined((MessageListDensity)i) ? (MessageListDensity)i : MessageListDensity.Comfortable;
        set
        {
            if (value == ListDensity) return;
            _values[ListDensityKey] = (int)value;
            ListDensityChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Message list width the person dragged to (reading pane on the right); NaN until they do.</summary>
    public double MessageListWidth
    {
        get => _values[ListWidthKey] is double d ? d : double.NaN;
        set => _values[ListWidthKey] = value;
    }

    /// <summary>The list's share of the height with the reading pane at the bottom; NaN until dragged.</summary>
    public double MessageListFraction
    {
        get => _values[ListFractionKey] is double d ? d : double.NaN;
        set => _values[ListFractionKey] = value;
    }

    /// <summary>The calendar view last picked (month, week or agenda). The page shows a smaller one when it doesn't fit.</summary>
    public CalendarViewMode CalendarView
    {
        get => _values[CalendarViewKey] is int i && Enum.IsDefined((CalendarViewMode)i) ? (CalendarViewMode)i : CalendarViewMode.Month;
        set => _values[CalendarViewKey] = (int)value;
    }

    /// <summary>Whether the folder pane is open (wide windows; narrow windows always tuck it away).</summary>
    public bool FolderPaneOpen
    {
        get => _values[FolderPaneOpenKey] is not bool b || b;
        set => _values[FolderPaneOpenKey] = value;
    }

    /// <summary>The window's size in screen pixels when Moth last closed, or null the first time.</summary>
    public (int Width, int Height)? WindowSize
    {
        get => _values[WindowWidthKey] is int w && _values[WindowHeightKey] is int h && w > 0 && h > 0 ? (w, h) : null;
        set
        {
            if (value is not { } size) return;
            _values[WindowWidthKey] = size.Width;
            _values[WindowHeightKey] = size.Height;
        }
    }

    /// <summary>Whether the window was maximized when Moth last closed.</summary>
    public bool WindowMaximized
    {
        get => _values[WindowMaximizedKey] is bool b && b;
        set => _values[WindowMaximizedKey] = value;
    }

    /// <summary>Whether event reminders show as Windows notifications. On unless turned off.</summary>
    public bool CalendarReminders
    {
        get => _values[CalendarRemindersKey] is not bool b || b;
        set => _values[CalendarRemindersKey] = value;
    }

    /// <summary>The section Settings showed last, so it opens there again.</summary>
    public string? SettingsSection
    {
        get => _values["SettingsSection"] as string;
        set => _values["SettingsSection"] = value;
    }

    /// <summary>Whether connected AI agents may use Moth. Off unless turned on.</summary>
    public bool AgentsEnabled
    {
        get => _values["AgentsEnabled"] is true;
        set => _values["AgentsEnabled"] = value;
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

    /// <summary>Whether package tracking is on: the Packages page and its button in the folder pane. On unless turned off.</summary>
    public bool PackageTracking
    {
        get => _values[PackageTrackingKey] is not bool b || b;
        set
        {
            if (value == PackageTracking) return;
            _values[PackageTrackingKey] = value;
            PackageTrackingChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Whether new shipping emails are searched for tracking numbers after each mail check. On unless turned off.</summary>
    public bool PackageAutoFind
    {
        get => _values[PackageAutoFindKey] is not bool b || b;
        set
        {
            if (value == PackageAutoFind) return;
            _values[PackageAutoFindKey] = value;
            PackageTrackingChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Whether a Windows notification says when a package is out for delivery, delivered, or has a problem. On unless turned off.</summary>
    public bool PackageNotifications
    {
        get => _values[PackageNotificationsKey] is not bool b || b;
        set => _values[PackageNotificationsKey] = value;
    }

    /// <summary>The account's saved color as "#RRGGBB", or null if it has none yet.</summary>
    public string? GetAccountColor(Guid accountId) =>
        _values[AccountColorPrefix + accountId] is string s && AccountColors.TryNormalize(s, out var hex) ? hex : null;

    /// <param name="raiseChanged">False when giving a new account its first color while the folder pane is being built.</param>
    public void SetAccountColor(Guid accountId, string hex, bool raiseChanged = true)
    {
        if (!AccountColors.TryNormalize(hex, out var normal)) throw new ArgumentException($"'{hex}' is not a color.");
        if (GetAccountColor(accountId) == normal) return;
        _values[AccountColorPrefix + accountId] = normal;
        if (raiseChanged) AccountColorChanged?.Invoke(this, accountId);
    }

    public void RemoveAccountColor(Guid accountId)
    {
        _values.Remove(AccountColorPrefix + accountId);
        _values.Remove(AccountCollapsedPrefix + accountId);
        _values.Remove(SignaturePrefix + accountId);
    }

    /// <summary>The account's signature (plain text, several lines), or empty for none.</summary>
    public string GetSignature(Guid accountId) => _values[SignaturePrefix + accountId] as string ?? string.Empty;

    public void SetSignature(Guid accountId, string signature)
    {
        signature = signature.ReplaceLineEndings("\n").TrimEnd();
        if (signature.Length == 0) _values.Remove(SignaturePrefix + accountId);
        else _values[SignaturePrefix + accountId] = signature;
    }

    /// <summary>Whether replies and forwards get the signature too (new mail always does). On unless turned off.</summary>
    public bool SignatureOnReplies
    {
        get => _values[SignatureOnRepliesKey] is not bool b || b;
        set => _values[SignatureOnRepliesKey] = value;
    }

    /// <summary>The choices for <see cref="UndoSendSeconds"/>, in Settings' order.</summary>
    public static IReadOnlyList<int> UndoSendChoices { get; } = [0, 5, 10, 20, 30];

    /// <summary>How long sent mail waits in the Outbox, so Undo can still stop it. 10 seconds unless changed.</summary>
    public int UndoSendSeconds
    {
        get => _values[UndoSendKey] is int i && UndoSendChoices.Contains(i) ? i : 10;
        set => _values[UndoSendKey] = value;
    }

    /// <summary>Whether the account's folders show in the folder pane (folded away when false).</summary>
    public bool GetAccountExpanded(Guid accountId) => _values[AccountCollapsedPrefix + accountId] is not true;

    public void SetAccountExpanded(Guid accountId, bool expanded)
    {
        if (expanded) _values.Remove(AccountCollapsedPrefix + accountId);
        else _values[AccountCollapsedPrefix + accountId] = true;
    }

    /// <summary>Whether the message list groups replies with what they answer, one row per conversation. On unless turned off.</summary>
    public bool ConversationView
    {
        get => _values[ConversationViewKey] is not bool b || b;
        set
        {
            if (value == ConversationView) return;
            _values[ConversationViewKey] = value;
            ConversationViewChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Whether new mail in an Inbox shows a Windows notification. On unless turned off.</summary>
    public bool NewMailAlerts
    {
        get => _values[NewMailAlertsKey] is not bool b || b;
        set => _values[NewMailAlertsKey] = value;
    }

    /// <summary>
    /// Whether closing the window keeps Moth running in the background (icon by the clock), so new-mail alerts,
    /// reminders and Send later keep working. On unless turned off.
    /// </summary>
    public bool RunInBackground
    {
        get => _values[RunInBackgroundKey] is not bool b || b;
        set => _values[RunInBackgroundKey] = value;
    }

    /// <summary>True once Moth has said (the first time the window was closed) that it keeps running.</summary>
    public bool BackgroundNoticeShown
    {
        get => _values[BackgroundNoticeShownKey] is true;
        set => _values[BackgroundNoticeShownKey] = value;
    }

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
}

/// <summary>What a swipe on a message does. The order is the one in Settings; the numbers are saved, so only add at the end.</summary>
public enum SwipeAction
{
    None = 0,
    Archive = 1,
    Delete = 2,
    ReadUnread = 3,
    Flag = 4,
    Pin = 5,
    SnoozeTomorrow = 6,
    Junk = 7,
    MoveTo = 8,
}
