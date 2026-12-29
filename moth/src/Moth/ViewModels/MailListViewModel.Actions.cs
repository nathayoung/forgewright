using CommunityToolkit.Mvvm.Input;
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
    // AllowConcurrentExecutions: the buttons stay usable while the server is still doing the last action.

    [RelayCommand(CanExecute = nameof(HasSelection), AllowConcurrentExecutions = true)]
    private Task ToggleFlagAsync() => ToggleFlagRowsAsync(SelectedMessage);

    /// <summary>Flags the row's newest message; on a flagged row, takes every flag off.</summary>
    public Task ToggleFlagAsync(MessageItem? message) => message is null ? Task.CompletedTask : SetFlagAsync([message], !message.IsFlagged);

    private Task SetFlagAsync(IReadOnlyList<MessageItem> rows, bool flagged) =>
        ChangeFlagAsync(rows, flagged ? rows.Where(r => !r.IsFlagged).Select(r => r.Summary) : rows.SelectMany(r => r.Members),
            MessageFlags.Flagged, flagged);

    [RelayCommand(CanExecute = nameof(HasSelection), AllowConcurrentExecutions = true)]
    private Task ToggleReadAsync() => ToggleReadRowsAsync(SelectedMessage);

    /// <summary>Moves the message to Trash (or deletes it for good when it is already in Trash).</summary>
    [RelayCommand(CanExecute = nameof(HasSelection), AllowConcurrentExecutions = true)]
    private Task DeleteAsync() => DeleteRowsAsync(SelectedMessage);

    /// <summary>Deletes just this row (a swipe), whatever else is selected.</summary>
    public Task DeleteAsync(MessageItem? message) => DeleteAsync(One(message));

    /// <summary>Deletes the row, or every selected row when it is one of them.</summary>
    public Task DeleteRowsAsync(MessageItem? row) => DeleteAsync(Targets(row));

    private Task DeleteAsync(IReadOnlyList<MessageItem> rows) => TakeAwayAsync(rows, "Deleted {0}", async (ids, undo) =>
    {
        await mail.DeleteAsync(ids, undo);
        return null;
    });

    private static IReadOnlyList<MessageItem> One(MessageItem? message) => message is null ? [] : [message];

    /// <summary>Moves the message to the account's Archive folder, if the server has one.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection), AllowConcurrentExecutions = true)]
    private Task ArchiveAsync() => ArchiveRowsAsync(SelectedMessage);

    /// <summary>Archives just this row (a swipe), whatever else is selected.</summary>
    public Task ArchiveAsync(MessageItem? message) => ArchiveAsync(One(message));

    /// <summary>Archives the row, or every selected row when it is one of them.</summary>
    public Task ArchiveRowsAsync(MessageItem? row) => ArchiveAsync(Targets(row));

    private Task ArchiveAsync(IReadOnlyList<MessageItem> rows) => TakeAwayAsync(rows, "Archived {0}", async (ids, undo) =>
        await mail.MoveToArchiveAsync(ids, undo) ? null : "This account has no Archive folder.");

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
    public Task ToggleFlagRowsAsync(MessageItem? row) =>
        row is null ? Task.CompletedTask : SetFlagAsync(Targets(row), !row.IsFlagged);

    /// <summary>Pins them all, or (when <paramref name="row"/> is pinned) unpins them all.</summary>
    public Task TogglePinRowsAsync(MessageItem? row)
    {
        if (row is null) return Task.CompletedTask;
        var pinned = row.IsPinned;
        return ForEachAsync(row, m => m.IsPinned == pinned ? TogglePinAsync(m) : Task.CompletedTask);
    }

    /// <summary>Marks them all read, or (when <paramref name="row"/> is read) all unread.</summary>
    public Task ToggleReadRowsAsync(MessageItem? row) => row is null ? Task.CompletedTask : MarkRowsAsync(row, !row.IsRead);

    public Task MarkRowsAsync(MessageItem? row, bool read) => MarkByHandAsync(Targets(row), read);

    /// <summary>Marks read or unread by hand (menu, button, Ctrl+Q / Ctrl+U): that choice beats any automatic marking.</summary>
    public Task MarkByHandAsync(MessageItem? message, bool read) => MarkByHandAsync(One(message), read);

    private Task MarkByHandAsync(IReadOnlyList<MessageItem> rows, bool read)
    {
        if (rows.Count == 0) return Task.CompletedTask;
        _markedByHand = rows.FirstOrDefault(r => ReadingMessage is { } open && r.Contains(open.Id)) ?? rows[^1];
        if (_markReadOnLeave is { } pending && rows.Any(r => r.Contains(pending.Id))) _markReadOnLeave = null;
        return SetReadAsync(rows, read);
    }

    /// <summary>The list's row for this message: a refresh after a mail check replaces the row objects.</summary>
    private MessageItem Current(MessageItem message) =>
        Messages.FirstOrDefault(m => m.Id == message.Id) ??
        (ReadingMessage?.Id == message.Id ? ReadingMessage : null) ??
        message;

    /// <summary>The last message marked read or unread by hand, so a pending automatic mark leaves it alone.</summary>
    private MessageItem? _markedByHand;

    /// <summary>Marks a row (every message of a conversation) or one message of a conversation read or unread.</summary>
    private Task SetReadAsync(MessageItem message, bool read) => SetReadAsync([message], read);

    /// <summary>Marks rows read or unread. Unread on a conversation row: just its newest message, the way Gmail and Outlook do it.</summary>
    private Task SetReadAsync(IReadOnlyList<MessageItem> rows, bool read) =>
        ChangeFlagAsync(rows, read ? rows.SelectMany(r => r.Members) : rows.Select(r => r.Summary), MessageFlags.Seen, read);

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

    /// <summary>Takes a message out of the list; if it was open, another opens (Settings > Reading: the next, the previous or none).</summary>
    private void Remove(MessageItem message)
    {
        if (TakeOut(message)) FolderChanged?.Invoke(this, message.FolderId);
    }

    /// <summary><see cref="Remove"/>, without having the folder's unread count read again. False if it wasn't in the list.</summary>
    private bool TakeOut(MessageItem message)
    {
        var index = Messages.IndexOf(message);
        if (index < 0) return false;
        if (_markReadOnLeave is { } pending && message.Contains(pending.Id)) _markReadOnLeave = null; // moved or deleted: nothing to mark
        var wasOpen = ReferenceEquals(message, SelectedMessage);
        Messages.RemoveAt(index);
        if (wasOpen) SelectedMessage = settings.AfterRemoving.IndexToOpen(index, Messages.Count) is >= 0 and var open ? Messages[open] : null;
        IsEmpty = Messages.Count == 0;
        return true;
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
