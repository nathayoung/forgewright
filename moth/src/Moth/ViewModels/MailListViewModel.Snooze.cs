using Moth.Models;

namespace Moth.ViewModels;

// Snooze and Unsnooze.
public sealed partial class MailListViewModel
{
    /// <summary>Hides the row until <paramref name="until"/>; it then comes back to the top, unread.</summary>
    public Task SnoozeAsync(MessageItem? message, DateTimeOffset until) => RunAsync(message, async m =>
    {
        foreach (var member in m.Members) await mail.SnoozeAsync(member.Id, until);
        var wasSnoozed = Folder is { IsSnoozedFolder: true };
        if (wasSnoozed) await RefreshAsync();
        else Remove(m);
        if (!wasSnoozed) AddUndo("Snoozed {0}", m, [], [.. m.Members.Select(x => x.Id)]);
        MarksChanged?.Invoke(this, EventArgs.Empty);
    });

    /// <summary>Brings a snoozed message back now.</summary>
    public Task UnsnoozeAsync(MessageItem? message) => RunAsync(message, async m =>
    {
        foreach (var member in m.Members) await mail.UnsnoozeAsync(member.Id);
        if (Folder is { IsSnoozedFolder: true }) Remove(m);
        else await RefreshAsync();
        MarksChanged?.Invoke(this, EventArgs.Empty);
    });
}
