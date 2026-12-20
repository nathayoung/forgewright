namespace WinUIMail.Core.Appearance;

/// <summary>Where the open message shows, next to the message list.</summary>
public enum ReadingPanePosition
{
    /// <summary>To the right of the list (the default).</summary>
    Right = 0,

    /// <summary>Below the list.</summary>
    Bottom = 1,

    /// <summary>No reading pane: the list fills the page and a message opens full size, with a back button.</summary>
    Off = 2,
}
