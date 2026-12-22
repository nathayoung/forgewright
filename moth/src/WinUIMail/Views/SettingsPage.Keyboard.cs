using WinUIMail.Models;

namespace WinUIMail.Views;

// Settings > Keyboard: the list of shortcuts.
public sealed partial class SettingsPage
{
    /// <summary>The shortcuts listed under Keyboard. Keep in step with MainWindow and MailPage key handling.</summary>
    public IReadOnlyList<ShortcutItem> Shortcuts { get; } =
    [
        new("New mail", "Ctrl+N"),
        new("Reply / reply all", "Ctrl+R", "Ctrl+Shift+R"),
        new("Forward", "Ctrl+Shift+F"),
        new("Send (in the new mail window)", "Ctrl+Enter"),
        new("Save draft (in the new mail window)", "Ctrl+S"),
        new("Search mail, or settings in Settings", "Ctrl+F", "Ctrl+E"),
        new("Mail, Calendar, People, Tasks, Packages", "Ctrl+1", "Ctrl+2", "Ctrl+3", "Ctrl+4", "Ctrl+5"),
        new("Settings", "Ctrl+,"),
        new("Check for new mail", "F5"),
        new("Delete the open message", "Delete"),
        new("Archive the open message", "Backspace"),
        new("Flag or unflag", "Insert"),
        new("Mark read / unread", "Ctrl+Q", "Ctrl+U"),
        new("Pin or unpin", "Ctrl+Shift+P"),
        new("Select every message in the list", "Ctrl+A"),
        new("Move to a folder", "Ctrl+Shift+V"),
        new("Junk / not junk", "Ctrl+Shift+J"),
        new("Undo delete, archive, junk, move or snooze", "Ctrl+Z"),
        new("Print", "Ctrl+P"),
        new("Back to the list (one pane at a time)", "Esc"),
        new("Bigger / smaller / normal message text", "Ctrl+Plus", "Ctrl+Minus", "Ctrl+0"),
    ];
}
