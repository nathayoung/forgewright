namespace WinUIMail.Core.Appearance;

/// <summary>When an unread message that is opened in the reading pane becomes read (Settings > Reading).</summary>
public enum MarkReadMode
{
    /// <summary>As soon as it opens. The default.</summary>
    WhenOpened = 0,

    /// <summary>After it has stayed open for <see cref="MarkReadModes.Delay"/>, so skimming past it leaves it unread.</summary>
    AfterDelay = 1,

    /// <summary>When another message (or folder) is opened, like classic Outlook's "when the selection changes".</summary>
    WhenLeaving = 2,

    /// <summary>Never by itself: the person uses Mark read (Ctrl+Q).</summary>
    Never = 3,
}

public static class MarkReadModes
{
    /// <summary>How long a message must stay open for <see cref="MarkReadMode.AfterDelay"/>.</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromSeconds(5);

    /// <summary>The mode for a setting saved before the choice existed: an on/off "mark read when opened" switch.</summary>
    public static MarkReadMode FromOldSwitch(bool? markReadOnOpen) =>
        markReadOnOpen == false ? MarkReadMode.Never : MarkReadMode.WhenOpened;
}
