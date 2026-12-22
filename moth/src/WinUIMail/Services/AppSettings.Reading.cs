using WinUIMail.Core.Appearance;

namespace WinUIMail.Services;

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

// Settings > Reading: how messages open and show, the buttons above them, swipes, snooze times and Undo.
public sealed partial class AppSettings
{
    private const string ReadingTextSizeKey = "ReadingTextSize";

    /// <summary>Raised after <see cref="ReadingTextSize"/> changes.</summary>
    public event EventHandler? ReadingTextSizeChanged;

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

    private const string MessageRendererKey = "MessageRenderer";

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

    private const string MarkReadKey = "MarkReadOnOpen"; // old on/off switch, read once to carry it over

    private const string MarkReadModeKey = "MarkReadMode";

    /// <summary>When an opened message becomes read. Defaults to "when opened", or "never" if the old switch was off.</summary>
    public MarkReadMode MarkRead
    {
        get => _values[MarkReadModeKey] is int i && Enum.IsDefined((MarkReadMode)i)
            ? (MarkReadMode)i
            : MarkReadModes.FromOldSwitch(_values[MarkReadKey] as bool?);
        set => _values[MarkReadModeKey] = (int)value;
    }

    private const string ConversationViewKey = "ConversationView";

    /// <summary>Raised after <see cref="ConversationView"/> changes.</summary>
    public event EventHandler? ConversationViewChanged;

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

    private const string ReadingButtonsKey = "ReadingButtons";

    /// <summary>Raised after <see cref="ReadingButtons"/> changes.</summary>
    public event EventHandler? ReadingButtonsChanged;

    /// <summary>The buttons above an open message, in the person's order.</summary>
    public IReadOnlyList<ReadingButtonPlace> ReadingButtons
    {
        get => Core.Appearance.ReadingButtons.Load(_values[ReadingButtonsKey] as string);
        set
        {
            var text = Core.Appearance.ReadingButtons.Save(value);
            if (text == _values[ReadingButtonsKey] as string) return;
            if (text is null) _values.Remove(ReadingButtonsKey);
            else _values[ReadingButtonsKey] = text;
            ReadingButtonsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private const string SwipeEnabledKey = "SwipeEnabled";

    private const string SwipeRightKey = "SwipeRight";

    private const string SwipeLeftKey = "SwipeLeft";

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

    public static IReadOnlyList<int> SnoozeMorningChoices { get; } = [5, 6, 7, 8, 9, 10, 11, 12];

    public static IReadOnlyList<int> SnoozeWeekendChoices { get; } = [6, 7, 8, 9, 10, 11, 12];

    public static IReadOnlyList<int> SnoozeLaterChoices { get; } = [1, 2, 3, 4, 6];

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

    public static IReadOnlyList<int> UndoBarChoices { get; } = [0, 4, 8, 15, 30];

    /// <summary>Seconds the Undo bar shows after deleting, archiving, moving or snoozing; 0 = never. 8 unless changed.</summary>
    public int UndoBarSeconds
    {
        get => Choice("UndoBarSeconds", UndoBarChoices, 8);
        set => SetChoice("UndoBarSeconds", UndoBarChoices, 8, value);
    }
}
