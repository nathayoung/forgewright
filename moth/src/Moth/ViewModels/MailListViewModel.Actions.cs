using CommunityToolkit.Mvvm.Input;
using Moth.Core;
using Moth.Core.Accounts;
using Moth.Core.Appearance;
using Moth.Core.Model;
using Moth.Core.Sending;
using Moth.Models;

namespace Moth.ViewModels;

// Actions on the open message or the selected rows: flag, read, pin, delete, archive, reply, save to a file. RunAsync, Remove and Current here are shared with the other files.
public sealed partial class MailListViewModel
{
    // The commands act on the open row; the list's right-click menu, hover buttons, swipes and keyboard shortcuts call
    // these methods (and those in .Moving.cs and .Snooze.cs) with any row, without opening it. A conversation row
    // acts on every message in it.

    // With several rows selected (Ctrl/Shift+click, Ctrl+A), the commands act on all of them.

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task ToggleFlagAsync() => ToggleFlagRowsAsync(SelectedMessage);

    /// <summary>Flags the row's newest message; on a flagged row, takes every flag off.</summary>
    public Task ToggleFlagAsync(MessageItem? message) => RunAsync(message, async m =>
    {
        if (m.IsFlagged)
        {
            foreach (var member in m.Members.Where(x => x.IsFlagged)) await mail.SetFlaggedAsync(member.Id, false);
            m.IsFlagged = false;
        }
        else
        {
            await mail.SetFlaggedAsync(m.Summary.Id, true);
            m.IsFlagged = true;
        }
    });

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task ToggleReadAsync() => ToggleReadRowsAsync(SelectedMessage);

    /// <summary>Moves the message to Trash (or deletes it for good when it is already in Trash).</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task DeleteAsync() => ForEachAsync(SelectedMessage, DeleteAsync);

    public Task DeleteAsync(MessageItem? message) => RunAsync(message, async m =>
    {
        var undo = new List<MovedMessage>();
        try
        {
            foreach (var member in m.Members) await mail.DeleteAsync(member.Id, undo);
            Remove(m);
        }
        finally
        {
            AddUndo("Deleted {0}", m, undo);
        }
    });

    /// <summary>Moves the message to the account's Archive folder, if the server has one.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task ArchiveAsync() => ForEachAsync(SelectedMessage, ArchiveAsync);

    public Task ArchiveAsync(MessageItem? message) => RunAsync(message, async m =>
    {
        var undo = new List<MovedMessage>();
        try
        {
            foreach (var member in m.Members)
            {
                if (!await ArchiveOneAsync(member.Id, member.FolderId, undo)) return;
            }

            Remove(m);
        }
        finally
        {
            AddUndo("Archived {0}", m, undo);
        }
    });

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task TogglePinAsync() => TogglePinRowsAsync(SelectedMessage);

    /// <summary>Pins the row to the top of its list, or unpins it.</summary>
    public Task TogglePinAsync(MessageItem? message) => RunAsync(message, async m =>
    {
        var pin = !m.IsPinned;
        if (pin) await mail.SetPinnedAsync(m.Summary.Id, true);
        else foreach (var member in m.Members) await mail.SetPinnedAsync(member.Id, false);
        m.IsPinned = pin;
        await RefreshAsync();
    });

    /// <summary>The rows selected in the list (set by the page). One row, or none, unless several are selected.</summary>
    public IReadOnlyList<MessageItem> SelectedRows { get; set; } = [];

    /// <summary>What an action on <paramref name="row"/> applies to: every selected row when it is one of several selected, else just it.</summary>
    public IReadOnlyList<MessageItem> Targets(MessageItem? row) =>
        row is null ? [] : SelectedRows.Count > 1 && SelectedRows.Contains(row) ? [.. SelectedRows] : [row];

    /// <summary>Runs <paramref name="action"/> on <paramref name="row"/>, or on every selected row when it is one of them.</summary>
    public async Task ForEachAsync(MessageItem? row, Func<MessageItem, Task> action)
    {
        var targets = Targets(row);
        var batch = targets.Count > 1 && _batch is null ? _batch = new UndoStep() : null;
        try
        {
            foreach (var target in targets) await action(target);
        }
        finally
        {
            if (batch is not null)
            {
                _batch = null;
                OfferUndo(batch);
            }
        }
    }

    /// <summary>Flags them all, or (when <paramref name="row"/> is flagged) unflags them all.</summary>
    public Task ToggleFlagRowsAsync(MessageItem? row)
    {
        if (row is null) return Task.CompletedTask;
        var flagged = row.IsFlagged;
        return ForEachAsync(row, m => m.IsFlagged == flagged ? ToggleFlagAsync(m) : Task.CompletedTask);
    }

    /// <summary>Pins them all, or (when <paramref name="row"/> is pinned) unpins them all.</summary>
    public Task TogglePinRowsAsync(MessageItem? row)
    {
        if (row is null) return Task.CompletedTask;
        var pinned = row.IsPinned;
        return ForEachAsync(row, m => m.IsPinned == pinned ? TogglePinAsync(m) : Task.CompletedTask);
    }

    /// <summary>Marks them all read, or (when <paramref name="row"/> is read) all unread.</summary>
    public Task ToggleReadRowsAsync(MessageItem? row) => row is null ? Task.CompletedTask : MarkRowsAsync(row, !row.IsRead);

    public Task MarkRowsAsync(MessageItem? row, bool read) => ForEachAsync(row, m => MarkByHandAsync(m, read));

    /// <summary>Marks read or unread by hand (menu, button, Ctrl+Q / Ctrl+U): that choice beats any automatic marking.</summary>
    public Task MarkByHandAsync(MessageItem? message, bool read)
    {
        if (message is not null)
        {
            _markedByHand = message;
            if (_markReadOnLeave is { } pending && message.Contains(pending.Id)) _markReadOnLeave = null;
        }

        return SetReadAsync(message, read);
    }

    /// <summary>The list's row for this message: a refresh after a mail check replaces the row objects.</summary>
    private MessageItem Current(MessageItem message) =>
        Messages.FirstOrDefault(m => m.Id == message.Id) ??
        (ReadingMessage?.Id == message.Id ? ReadingMessage : null) ??
        message;

    /// <summary>The last message marked read or unread by hand, so a pending automatic mark leaves it alone.</summary>
    private MessageItem? _markedByHand;

    /// <summary>Marks a row (every message of a conversation) or one message of a conversation read or unread.</summary>
    private Task SetReadAsync(MessageItem? message, bool read) => RunAsync(message, async m =>
    {
        // Unread on a conversation row: just its newest message, the way Gmail and Outlook do it.
        var targets = read ? m.Members.Where(x => !x.IsRead).ToList() : [m.Summary];
        if (targets.Count == 0 && m.IsRead == read) return;
        foreach (var target in targets)
        {
            if (target.IsRead == read) continue;
            await mail.SetReadAsync(target.Id, read);
            foreach (var row in Messages.Where(r => r.Contains(target.Id))) row.SetMemberRead(target.Id, read);
            foreach (var shown in ConversationMessages.Where(r => r.Id == target.Id)) shown.IsRead = read;
            if (ReadingMessage?.Id == target.Id) ReadingMessage.IsRead = read;
        }

        if (!m.IsConversation) m.IsRead = read;
        FolderChanged?.Invoke(this, m.FolderId);
    });

    /// <summary>
    /// What a reply, reply all or forward of <paramref name="message"/> starts with: sent from the account it arrived in,
    /// with the message itself quoted under the text. Null (and a message shown) if the message couldn't be read.
    /// </summary>
    public async Task<ComposeStart?> StartComposeAsync(MessageItem? message, ComposeKind kind)
    {
        if (message is null) return null;
        ErrorMessage = null;
        try
        {
            var folder = await mail.Store.GetFolderAsync(message.FolderId)
                ?? throw new InvalidOperationException("This message's folder is gone. Check for new mail and try again.");
            var account = (await mail.GetAccountsAsync()).FirstOrDefault(a => a.Id == folder.AccountId)
                ?? throw new InvalidOperationException("This message's account was removed.");
            // The open message's body is already here; any other is read from the cache or downloaded.
            var body = ReadingMessage?.Id == message.Id && (BodyHtml is not null || BodyText is not null)
                ? new MessageBody { MessageId = message.Id, HtmlBody = BodyHtml, TextBody = BodyText }
                : await mail.GetBodyAsync(message.Id);
            return ComposeStart.For(kind, account.Id, account.EmailAddress, message.Summary, body);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Couldn't start the reply. {MailErrorMessages.Describe(ex)}";
            return null;
        }
    }

    /// <summary>Downloads the whole message into an .eml file at <paramref name="path"/>. False (and a message shown) if it failed.</summary>
    public async Task<bool> SaveMessageToFileAsync(MessageItem message, string path)
    {
        var saved = false;
        await RunAsync(message, async m =>
        {
            await using (var file = File.Create(path))
            {
                await mail.SaveMessageAsync(m.Id, file);
            }

            saved = true;
        });
        if (!saved) TryDelete(path);
        return saved;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Archives one message by id (also from a notification's Archive button). False when there is no Archive folder.</summary>
    public async Task<bool> ArchiveOneAsync(long messageId, long folderId, ICollection<MovedMessage>? undo = null)
    {
        // The message's own folder: in search results that need not be the folder open in the pane.
        if (await mail.Store.GetFolderAsync(folderId) is not { } folder) return false;
        var archive = (await mail.GetFoldersAsync(folder.AccountId))
            .FirstOrDefault(f => f.Role is FolderRole.Archive or FolderRole.All);
        if (archive is null)
        {
            ErrorMessage = "This account has no Archive folder.";
            return false;
        }

        if (archive.Id != folder.Id) await mail.MoveAsync(messageId, archive.Id, undo);
        return true;
    }

    /// <summary>Takes a message out of the list; if it was open, another opens (Settings > Reading: the next, the previous or none).</summary>
    private void Remove(MessageItem message)
    {
        var index = Messages.IndexOf(message);
        if (index < 0) return;
        if (_markReadOnLeave is { } pending && message.Contains(pending.Id)) _markReadOnLeave = null; // moved or deleted: nothing to mark
        var wasOpen = ReferenceEquals(message, SelectedMessage);
        Messages.RemoveAt(index);
        if (wasOpen) SelectedMessage = settings.AfterRemoving.IndexToOpen(index, Messages.Count) is >= 0 and var open ? Messages[open] : null;
        IsEmpty = Messages.Count == 0;
        FolderChanged?.Invoke(this, message.FolderId);
    }

    private async Task RunAsync(MessageItem? message, Func<MessageItem, Task> action)
    {
        if (message is null) return;
        ErrorMessage = null;
        try
        {
            await action(message);
        }
        catch (Exception ex)
        {
            ErrorMessage = MailErrorMessages.Describe(ex);
        }
        finally
        {
            _actionsDone++;
        }
    }
}
