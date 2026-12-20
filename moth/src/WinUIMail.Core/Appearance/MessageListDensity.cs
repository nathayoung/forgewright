namespace WinUIMail.Core.Appearance;

/// <summary>How much room each message takes in the message list.</summary>
public enum MessageListDensity
{
    /// <summary>Sender picture, sender, subject and a preview line (the default).</summary>
    Comfortable = 0,

    /// <summary>Two short lines (sender and date, subject), no picture or preview: more messages fit.</summary>
    Compact = 1,
}
