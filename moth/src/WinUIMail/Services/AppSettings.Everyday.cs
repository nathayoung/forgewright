using WinUIMail.Core.Appearance;

namespace WinUIMail.Services;

/// <summary>The round pictures with initials in the message list and above an open message.</summary>
public enum SenderPictures
{
    /// <summary>Each person has a color, the same as on the People page.</summary>
    Colored = 0,
    Plain = 1,
    None = 2,
}

/// <summary>The page Moth opens on.</summary>
public enum StartPage
{
    Mail = 0,
    Calendar = 1,
    People = 2,
    Tasks = 3,
    Packages = 4,
}

// How the list looks, what opens next, Undo, the attachment reminder, quiet hours and the start page.
public sealed partial class AppSettings
{
    /// <summary>Raised after <see cref="PreviewLines"/> or <see cref="SenderPictures"/> changes.</summary>
    public event EventHandler? ListLookChanged;

    public static IReadOnlyList<int> PreviewLineChoices { get; } = [0, 1, 2, 3];

    /// <summary>Lines of text under the subject in a comfortable list. 1 unless changed.</summary>
    public int PreviewLines
    {
        get => Choice("PreviewLines", PreviewLineChoices, 1);
        set { if (SetChoice("PreviewLines", PreviewLineChoices, 1, value)) ListLookChanged?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>Sender pictures: colored unless changed.</summary>
    public SenderPictures SenderPictures
    {
        get => (SenderPictures)Choice("SenderPictures", [0, 1, 2], 0);
        set { if (SetChoice("SenderPictures", [0, 1, 2], 0, (int)value)) ListLookChanged?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>What opens after the open message is deleted, archived or moved. The next one unless changed.</summary>
    public AfterRemoving AfterRemoving
    {
        get => (AfterRemoving)Choice("AfterRemoving", [0, 1, 2], 0);
        set => SetChoice("AfterRemoving", [0, 1, 2], 0, (int)value);
    }

    /// <summary>The reading pane's width changed (Settings > Reading).</summary>
    public event EventHandler? ReadingWidthChanged;

    /// <summary>
    /// Whether the open message's header and body fill the reading pane, or stop at a comfortable width
    /// (about 900 pixels) in wide windows. Fills the pane unless changed.
    /// </summary>
    public bool ReadingComfortableWidth
    {
        get => Choice("ReadingWidth", [0, 1], 0) == 1;
        set { if (SetChoice("ReadingWidth", [0, 1], 0, value ? 1 : 0)) ReadingWidthChanged?.Invoke(this, EventArgs.Empty); }
    }

    public static IReadOnlyList<int> UndoBarChoices { get; } = [0, 4, 8, 15, 30];

    /// <summary>Seconds the Undo bar shows after deleting, archiving, moving or snoozing; 0 = never. 8 unless changed.</summary>
    public int UndoBarSeconds
    {
        get => Choice("UndoBarSeconds", UndoBarChoices, 8);
        set => SetChoice("UndoBarSeconds", UndoBarChoices, 8, value);
    }

    /// <summary>Asks before sending mail that mentions an attachment but has none. On unless turned off.</summary>
    public bool AttachmentReminder
    {
        get => _values["AttachmentReminder"] is not bool b || b;
        set => _values["AttachmentReminder"] = value;
    }

    /// <summary>The page Moth opens on. Mail unless changed.</summary>
    public StartPage StartPage
    {
        get => (StartPage)Choice("StartPage", [0, 1, 2, 3, 4], 0);
        set => SetChoice("StartPage", [0, 1, 2, 3, 4], 0, (int)value);
    }

    // ------------------------------------------------------------ quiet hours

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
