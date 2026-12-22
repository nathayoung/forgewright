using Moth.Core;
using Moth.Core.Model;
using Moth.Models;

namespace Moth.ViewModels;

// Moving and copying: dragging to a folder, Move to / Copy to, Junk and Block sender.
public sealed partial class MailListViewModel
{
    /// <summary>Messages being dragged from the list right now, so the folder pane can take them. Null when no drag.</summary>
    public IReadOnlyList<MessageItem>? DraggedMessages { get; set; }

    /// <summary>True if <paramref name="message"/> can be dropped on <paramref name="target"/>: a real folder of the same account it isn't already in.</summary>
    public bool CanMoveTo(MessageItem message, FolderItem target)
    {
        if (target.IsVirtual || !target.Folder.CanSelect) return false;
        if (FolderLookup?.Invoke() is not { } folders || !folders.TryGetValue(message.FolderId, out var from)) return false;
        return from.AccountId == target.AccountId && message.Members.Any(m => m.FolderId != target.Id);
    }

    /// <summary>Moves a row (every message of a conversation) to <paramref name="target"/>, such as when dropped on it.</summary>
    public Task MoveToFolderAsync(MessageItem? message, FolderItem target) => RunAsync(message, async m =>
    {
        if (!CanMoveTo(m, target)) return;
        var undo = new List<MovedMessage>();
        try
        {
            foreach (var member in m.Members.Where(x => x.FolderId != target.Id)) await mail.MoveAsync(member.Id, target.Id, undo);
            if (Folder?.Id == target.Id) await RefreshAsync();
            else Remove(m);
        }
        finally
        {
            // The folder's name is text, not a format: braces in it are doubled.
            AddUndo($"Moved {{0}} to {target.Name.Replace("{", "{{").Replace("}", "}}")}", m, undo);
        }
        FolderChanged?.Invoke(this, target.Id);
    });

    /// <summary>The folder a row's newest message is in, from the folder pane.</summary>
    public FolderItem? FolderOf(MessageItem message) =>
        FolderLookup?.Invoke() is { } folders && folders.TryGetValue(message.FolderId, out var f) ? f : null;

    /// <summary>True when the row is in a Junk folder, so "Not junk" fits better than "Junk".</summary>
    public bool IsInJunk(MessageItem message) => FolderOf(message)?.Role == FolderRole.Junk;

    /// <summary>Folders a row can be moved or copied to: the real folders of its account, other than its own.</summary>
    public IReadOnlyList<FolderItem> FolderChoices(MessageItem message)
    {
        if (FolderOf(message) is not { } own || FolderLookup?.Invoke() is not { } folders) return [];
        return folders.Values
            .Where(f => f.AccountId == own.AccountId && !f.IsVirtual && f.Folder.CanSelect && f.Id != own.Id)
            .OrderBy(f => FolderItem.RoleOrder(f.Role))
            .ThenBy(f => f.Folder.FullName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Copies a row (every message of a conversation) to <paramref name="target"/>; the copy shows after that folder's next sync.</summary>
    public Task CopyToFolderAsync(MessageItem? message, FolderItem target) => RunAsync(message, async m =>
    {
        if (FolderOf(m)?.AccountId != target.AccountId) return;
        foreach (var member in m.Members.Where(x => x.FolderId != target.Id)) await mail.CopyAsync(member.Id, target.Id);
        FolderChanged?.Invoke(this, target.Id);
    });

    /// <summary>Moves a row to its account's Junk folder, or out of Junk back to the Inbox.</summary>
    public Task JunkAsync(MessageItem? message) => RunAsync(message, async m =>
    {
        var notJunk = IsInJunk(m);
        var undo = new List<MovedMessage>();
        try
        {
            foreach (var member in m.Members)
            {
                var done = notJunk ? await mail.NotJunkAsync(member.Id, undo) : await mail.MoveToJunkAsync(member.Id, undo);
                if (!done)
                {
                    ErrorMessage = notJunk ? "This account has no Inbox." : "This account has no Junk folder.";
                    return;
                }
            }
            Remove(m);
        }
        finally
        {
            AddUndo(notJunk ? "Moved {0} to the Inbox" : "Moved {0} to Junk", m, undo);
        }
    });

    /// <summary>Blocks the row's sender: their mail from now on goes to Trash (a rule in Settings > Rules), and so does this.</summary>
    public Task BlockSenderAsync(MessageItem? message) => RunAsync(message, async m =>
    {
        if (m.Summary.From?.Address is not { } address) return;
        await mail.BlockSenderAsync(m.Summary.Id);
        foreach (var member in m.Members.Where(x => x.Id != m.Summary.Id &&
                     string.Equals(x.From?.Address, address, StringComparison.OrdinalIgnoreCase)))
            await mail.DeleteAsync(member.Id);
        if (m.Members.All(x => string.Equals(x.From?.Address, address, StringComparison.OrdinalIgnoreCase))) Remove(m);
        else await RefreshAsync();
    });
}
