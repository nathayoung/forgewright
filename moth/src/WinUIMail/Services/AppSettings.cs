using Windows.Foundation.Collections;
using Windows.Storage;

namespace WinUIMail.Services;

/// <summary>
/// The person's choices, saved in the app's Windows settings store (ApplicationData.LocalSettings), so they survive
/// restarts and updates. Removing the app removes them. Change events fire on the UI thread that made the change.
/// <para>
/// Each Settings section has its own file: AppSettings.Reading.cs holds Settings > Reading, and so on. This file has
/// the shared helpers and what Moth remembers on its own (window size, pane widths, the last Settings section).
/// </para>
/// </summary>
public sealed partial class AppSettings
{
    private readonly SavedValues _values;

    public AppSettings() => _values = new(ApplicationData.Current.LocalSettings.Values, key => SettingChanged?.Invoke(this, key));

    /// <summary>
    /// Raised after any saved value really changes, with its key. The specific events (<see cref="ReadingPaneChanged"/>
    /// and the rest) are for parts of Moth that react to one setting; this one is for showing them all, as Settings does.
    /// </summary>
    public event EventHandler<string>? SettingChanged;

    // Numbers chosen in Settings from a list (snooze hours, sync minutes...). Each has its choices, in Settings order,
    // and a default; an unknown saved value falls back to the default.
    private int Choice(string key, IReadOnlyList<int> choices, int fallback) =>
        _values[key] is int i && choices.Contains(i) ? i : fallback;

    private bool SetChoice(string key, IReadOnlyList<int> choices, int fallback, int value)
    {
        if (!choices.Contains(value) || Choice(key, choices, fallback) == value) return false;
        _values[key] = value;
        return true;
    }

    /// <summary>Saves an on/off setting and raises <paramref name="changed"/> if it really changed.</summary>
    private void SetFlag(string key, bool fallback, bool value, EventHandler? changed)
    {
        var current = _values[key] is bool b ? b : fallback;
        if (current == value) return;
        _values[key] = value;
        changed?.Invoke(this, EventArgs.Empty);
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

    private const string WindowWidthKey = "WindowWidth";

    private const string WindowHeightKey = "WindowHeight";

    private const string WindowMaximizedKey = "WindowMaximized";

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

    private const string ListWidthKey = "MessageListWidth";

    private const string ListFractionKey = "MessageListFraction";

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

    private const string FolderPaneOpenKey = "FolderPaneOpen";

    /// <summary>Whether the folder pane is open (wide windows; narrow windows always tuck it away).</summary>
    public bool FolderPaneOpen
    {
        get => _values[FolderPaneOpenKey] is not bool b || b;
        set => _values[FolderPaneOpenKey] = value;
    }

    /// <summary>The section Settings showed last, so it opens there again.</summary>
    public string? SettingsSection
    {
        get => _values["SettingsSection"] as string;
        set => _values["SettingsSection"] = value;
    }

    /// <summary>The Windows settings store, telling <see cref="SettingChanged"/> when a value really changes.</summary>
    private sealed class SavedValues(IPropertySet values, Action<string> changed)
    {
        public object? this[string key]
        {
            get => values.TryGetValue(key, out var value) ? value : null;
            set
            {
                if (Equals(this[key], value)) return;
                values[key] = value;
                changed(key);
            }
        }

        public void Remove(string key)
        {
            if (values.Remove(key)) changed(key);
        }
    }
}
