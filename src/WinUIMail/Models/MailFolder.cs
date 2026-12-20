namespace WinUIMail.Models;

/// <summary>A mail folder shown in the navigation pane.</summary>
/// <param name="Id">Stable identifier for the folder.</param>
/// <param name="Name">Display name.</param>
/// <param name="Glyph">Segoe Fluent Icons glyph for the folder.</param>
/// <param name="UnreadCount">Number of unread messages, shown as an info badge.</param>
public sealed record MailFolder(string Id, string Name, string Glyph, int UnreadCount)
{
    public bool HasUnread => UnreadCount > 0;
}
