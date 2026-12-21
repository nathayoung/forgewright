namespace WinUIMail.Core.Appearance;

/// <summary>
/// How an HTML email is drawn in the reading pane (Settings > Reading). The numbers are saved, so only add at the end.
/// </summary>
public enum MessageRenderer
{
    /// <summary>Moth's own drawing with WinUI text, links, lists, tables and pictures. Light on memory. The default.</summary>
    Native = 0,

    /// <summary>
    /// The Edge engine (WebView2), for the sender's full layout, colors and fonts. Scripts stay off and
    /// remote pictures stay blocked unless allowed for the message. Starts its own Edge processes, which use more memory.
    /// </summary>
    WebView = 1,
}
