using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinUIMail.Core;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Appearance;
using WinUIMail.Core.Model;
using WinUIMail.Core.Sending;
using WinUIMail.Models;

namespace WinUIMail.ViewModels;

/// <summary>Drives the message list and reading pane for one folder.</summary>
public sealed partial class MailListViewModel(MailService mail, Services.AppSettings settings) : ObservableObject
{
    /// <summary>How many of the newest messages to show. Paging further back comes later.</summary>
    private const int PageSize = 300;

    /// <summary>How many search results to show.</summary>
    private const int SearchLimit = 300;

    private CancellationTokenSource? _bodyLoad;

    /// <summary>Set to "when I move to another message": the open unread message, marked read once the person leaves it.</summary>
    private MessageItem? _markReadOnLeave;

    /// <summary>Counts list changes (folder opened, search run), so a slow load can tell it is out of date.</summary>
    private int _listVersion;

    /// <summary>The words being searched for, or null when a folder is shown.</summary>
    private string? _searchQuery;

    /// <summary>The folders in the pane by id; search uses it for each result's account and color.</summary>
    public Func<IReadOnlyDictionary<long, FolderItem>>? FolderLookup { get; set; }

    public bool IsSearching => _searchQuery is not null;

    public ObservableCollection<MessageItem> Messages { get; } = [];

    /// <summary>Raised with a folder id when something here changed its unread count.</summary>
    public event EventHandler<long>? FolderChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FolderName))]
    [NotifyPropertyChangedFor(nameof(AccountEmail))]
    [NotifyPropertyChangedFor(nameof(AccountBrush))]
    public partial FolderItem? Folder { get; set; }

    /// <summary>The heading above the list: the folder's name, or what is being searched for.</summary>
    public string FolderName => _searchQuery is { } q ? $"Results for \u201C{q}\u201D" : Folder?.Name ?? string.Empty;

    /// <summary>Shown when the list is empty.</summary>
    public string EmptyText => IsSearching
        ? Filter == MessageFilter.All
            ? "No downloaded mail matches. Only mail already on this PC is searched."
            : $"No {Filter.ToString().ToLowerInvariant()} mail matches."
        : Filter.EmptyText();

    /// <summary>All, unread only, or flagged only (the filter menu above the list).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText), nameof(IsFiltered), nameof(FilterLabel))]
    public partial MessageFilter Filter { get; set; }

    public bool IsFiltered => Filter != MessageFilter.All;

    /// <summary>"All", "Unread" or "Flagged", next to the filter button.</summary>
    public string FilterLabel => Filter.ToString();

    partial void OnFilterChanged(MessageFilter value) => _ = RefreshAsync();

    /// <summary>The account the open message belongs to, shown above it.</summary>
    public string AccountEmail => SelectedMessage?.AccountEmail ?? Folder?.AccountEmail ?? string.Empty;

    public Microsoft.UI.Xaml.Media.SolidColorBrush? AccountBrush => SelectedMessage?.AccountBrush ?? Folder?.AccountBrush;

    /// <summary>
    /// The folder pane was rebuilt (for example after an account's color changed) and this is the
    /// new object for the open folder: take its color without reloading the list.
    /// </summary>
    public void FolderReplaced(FolderItem folder)
    {
        if (Folder?.Id != folder.Id || ReferenceEquals(Folder, folder)) return;
        Folder = folder;
        // Search results and "All inboxes" come from many folders; the next refresh recolors them.
        if (IsSearching || folder.IsAllInboxes) return;
        foreach (var message in Messages)
        {
            message.AccountBrush = folder.AccountBrush;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(HasNoSelection))]
    [NotifyPropertyChangedFor(nameof(AccountEmail))]
    [NotifyPropertyChangedFor(nameof(AccountBrush))]
    [NotifyCanExecuteChangedFor(nameof(ToggleFlagCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleReadCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    [NotifyCanExecuteChangedFor(nameof(ArchiveCommand))]
    [NotifyPropertyChangedFor(nameof(IsDraftOpen))]
    public partial MessageItem? SelectedMessage { get; set; }

    public bool HasSelection => SelectedMessage is not null;

    /// <summary>The open message is a draft (in a Drafts folder, or marked as one): it gets an Edit draft button.</summary>
    public bool IsDraftOpen => SelectedMessage is { } m &&
                               (m.Summary.Flags.HasFlag(MessageFlags.Draft) || Folder?.Role == FolderRole.Drafts && !IsSearching);

    public bool HasNoSelection => SelectedMessage is null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    public partial bool IsEmpty { get; set; }

    [ObservableProperty]
    public partial bool IsLoadingBody { get; set; }

    /// <summary>Plain-text body, shown when the message has no HTML part.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowText))]
    public partial string? BodyText { get; set; }

    /// <summary>HTML body. The page shows it in a locked-down web view.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowHtml))]
    [NotifyPropertyChangedFor(nameof(ShowText))]
    public partial string? BodyHtml { get; set; }

    public bool ShowHtml => BodyHtml is not null;

    public bool ShowText => BodyHtml is null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAttachmentNames))]
    public partial string AttachmentNames { get; set; } = string.Empty;

    public bool HasAttachmentNames => AttachmentNames.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>Shows a folder's cached messages. Nothing is selected, so nothing is marked read by accident.</summary>
    [RelayCommand]
    private async Task LoadFolderAsync(FolderItem? folder)
    {
        var version = ++_listVersion;
        _searchQuery = null;
        Folder = folder;
        OnPropertyChanged(nameof(FolderName));
        SelectedMessage = null;
        ErrorMessage = null;
        Messages.Clear();
        if (folder is null)
        {
            IsEmpty = false;
            return;
        }

        var rows = await FetchAsync();
        if (version != _listVersion) return; // another folder or a search was opened meanwhile
        foreach (var (summary, from) in rows)
        {
            Messages.Add(new MessageItem(summary, from.AccountBrush, from.AccountEmail));
        }

        IsEmpty = Messages.Count == 0;
    }

    /// <summary>
    /// Shows the downloaded messages of every account that contain all the words in
    /// <paramref name="query"/>, newest first. Gmail keeps a message in Inbox and All Mail at once;
    /// such copies show once.
    /// </summary>
    public async Task SearchAsync(string query)
    {
        var version = ++_listVersion;
        _searchQuery = query;
        OnPropertyChanged(nameof(FolderName));
        OnPropertyChanged(nameof(EmptyText));
        SelectedMessage = null;
        ErrorMessage = null;

        var rows = await FetchAsync();
        if (version != _listVersion) return;
        Messages.Clear();
        foreach (var (summary, from) in rows)
        {
            Messages.Add(new MessageItem(summary, from.AccountBrush, from.AccountEmail));
        }

        IsEmpty = Messages.Count == 0;
    }

    /// <summary>The rows for the open folder or search, each with the folder it is in.</summary>
    private async Task<IReadOnlyList<(MessageSummary Summary, FolderItem Folder)>> FetchAsync()
    {
        if (_searchQuery is { } query)
        {
            var folders = FolderLookup?.Invoke() ?? new Dictionary<long, FolderItem>();
            var found = await mail.Store.SearchAsync(null, query, SearchLimit * 2);
            var rows = new List<(MessageSummary, FolderItem)>();
            var seen = new Dictionary<(Guid, string), int>();
            foreach (var summary in found)
            {
                // Hidden folders (not in the pane) are left out.
                if (!folders.TryGetValue(summary.FolderId, out var folder)) continue;
                if (!Filter.Matches(summary)) continue;
                if (summary.MessageId is { Length: > 0 } id)
                {
                    var key = (folder.AccountId, id);
                    if (seen.TryGetValue(key, out var at))
                    {
                        // Prefer the copy in a real folder over Gmail's All Mail.
                        if (rows[at].Item2.Role == FolderRole.All && folder.Role != FolderRole.All) rows[at] = (summary, folder);
                        continue;
                    }

                    seen[key] = rows.Count;
                }

                rows.Add((summary, folder));
                if (rows.Count == SearchLimit) break;
            }

            return rows;
        }

        if (Folder is { IsAllInboxes: true })
        {
            // Every account's inbox, newest first across all of them.
            var inboxes = (FolderLookup?.Invoke().Values ?? [])
                .Where(f => f.Role == FolderRole.Inbox && !f.IsAllInboxes)
                .ToList();
            var rows = new List<(MessageSummary, FolderItem)>();
            foreach (var inbox in inboxes)
            {
                rows.AddRange((await mail.GetMessagesAsync(inbox.Id, 0, PageSize))
                    .Where(s => Filter.Matches(s))
                    .Select(s => (s, inbox)));
            }

            return rows.OrderByDescending(r => r.Item1.Date).Take(PageSize).ToList();
        }

        if (Folder is { } open)
        {
            return (await mail.GetMessagesAsync(open.Id, 0, PageSize))
                .Where(s => Filter.Matches(s))
                .Select(s => (s, open))
                .ToList();
        }

        return [];
    }

    /// <summary>Re-reads the open folder or search after a sync, keeping the selection and scroll position.</summary>
    public async Task RefreshAsync()
    {
        if (Folder is null && !IsSearching) return;
        var version = _listVersion;
        var fresh = await FetchAsync();
        if (version != _listVersion) return; // the user moved to another folder or search meanwhile

        var shown = Messages.ToDictionary(m => m.Id);
        var freshIds = fresh.Select(r => r.Summary.Id).ToHashSet();

        // Drop rows that are gone, then walk the new order, reusing rows that are still there.
        for (var i = Messages.Count - 1; i >= 0; i--)
        {
            if (!freshIds.Contains(Messages[i].Id))
            {
                if (ReferenceEquals(Messages[i], SelectedMessage)) SelectedMessage = null;
                Messages.RemoveAt(i);
            }
        }

        for (var i = 0; i < fresh.Count; i++)
        {
            var (summary, from) = fresh[i];
            if (shown.TryGetValue(summary.Id, out var existing))
            {
                existing.Update(summary);
                existing.AccountBrush = from.AccountBrush;
                var at = Messages.IndexOf(existing);
                if (at != i) Messages.Move(at, i);
            }
            else
            {
                Messages.Insert(i, new MessageItem(summary, from.AccountBrush, from.AccountEmail));
            }
        }

        IsEmpty = Messages.Count == 0;
    }

    partial void OnSelectedMessageChanged(MessageItem? oldValue, MessageItem? newValue)
    {
        if (oldValue?.Id == newValue?.Id && newValue is not null) return;
        if (_markReadOnLeave is { } left && left.Id != newValue?.Id)
        {
            _markReadOnLeave = null;
            _ = SetReadAsync(Current(left), true);
        }

        _ = LoadBodyAsync(newValue);
    }

    /// <summary>
    /// "After 5 seconds open": opening another message cancels the wait (same token as the body load), and marking it
    /// read or unread by hand meanwhile wins.
    /// </summary>
    private async Task MarkReadLaterAsync(MessageItem message, CancellationToken ct)
    {
        try
        {
            await Task.Delay(MarkReadModes.Delay, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        message = Current(message);
        if (!message.IsRead && _markedByHand?.Id != message.Id) await SetReadAsync(message, true);
    }

    private async Task LoadBodyAsync(MessageItem? message)
    {
        _bodyLoad?.Cancel();
        _markedByHand = null;
        BodyText = null;
        BodyHtml = null;
        AttachmentNames = string.Empty;
        if (message is null)
        {
            IsLoadingBody = false;
            return;
        }

        var cts = _bodyLoad = new CancellationTokenSource();
        IsLoadingBody = true;
        try
        {
            // Downloads the body the first time; after that it comes from the cache.
            var body = await mail.GetBodyAsync(message.Id, cts.Token);
            if (cts.IsCancellationRequested) return;

            BodyHtml = body.HtmlBody;
            BodyText = body.TextBody ?? (body.HtmlBody is null ? "(This message has no text.)" : null);
            AttachmentNames = string.Join(", ", body.Attachments.Select(a => a.FileName));
            if (await mail.Store.GetMessageAsync(message.Id) is { Preview: { } preview })
            {
                message.Preview = Core.Sync.Previews.Clean(preview);
            }

            // Marked read as chosen in Settings > Reading.
            if (!message.IsRead)
            {
                switch (settings.MarkRead)
                {
                    case MarkReadMode.WhenOpened:
                        await SetReadAsync(message, true);
                        break;
                    case MarkReadMode.AfterDelay:
                        _ = MarkReadLaterAsync(message, cts.Token);
                        break;
                    case MarkReadMode.WhenLeaving:
                        _markReadOnLeave = message;
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
            {
                BodyText = string.Empty;
                ErrorMessage = $"Couldn't open this message. {MailErrorMessages.Describe(ex)}";
            }
        }
        finally
        {
            if (ReferenceEquals(_bodyLoad, cts)) IsLoadingBody = false;
        }
    }

    // ------------------------------------------------------------ message actions
    // The commands act on the open message; the list's right-click menu, hover buttons and
    // keyboard shortcuts call the methods below with any message, without opening it.

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task ToggleFlagAsync() => ToggleFlagAsync(SelectedMessage);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task ToggleReadAsync() => SelectedMessage is { } m ? MarkByHandAsync(m, !m.IsRead) : Task.CompletedTask;

    /// <summary>Moves the message to Trash (or deletes it for good when it is already in Trash).</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task DeleteAsync() => DeleteAsync(SelectedMessage);

    /// <summary>Moves the message to the account's Archive folder, if the server has one.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task ArchiveAsync() => ArchiveAsync(SelectedMessage);

    public Task ToggleFlagAsync(MessageItem? message) => RunAsync(message, async m =>
    {
        await mail.SetFlaggedAsync(m.Id, !m.IsFlagged);
        m.IsFlagged = !m.IsFlagged;
    });

    /// <summary>Marks read or unread by hand (menu, button, Ctrl+Q / Ctrl+U): that choice beats any automatic marking.</summary>
    public Task MarkByHandAsync(MessageItem? message, bool read)
    {
        if (message is not null)
        {
            _markedByHand = message;
            if (_markReadOnLeave?.Id == message.Id) _markReadOnLeave = null;
        }

        return SetReadAsync(message, read);
    }

    /// <summary>The list's row for this message: a refresh after a mail check replaces the row objects.</summary>
    private MessageItem Current(MessageItem message) => Messages.FirstOrDefault(m => m.Id == message.Id) ?? message;

    /// <summary>The last message marked read or unread by hand, so a pending automatic mark leaves it alone.</summary>
    private MessageItem? _markedByHand;

    private Task SetReadAsync(MessageItem? message, bool read) => RunAsync(message, async m =>
    {
        if (m.IsRead == read) return;
        await mail.SetReadAsync(m.Id, read);
        m.IsRead = read;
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
            var body = SelectedMessage?.Id == message.Id && (BodyHtml is not null || BodyText is not null)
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

    public Task DeleteAsync(MessageItem? message) => RunAsync(message, async m =>
    {
        await mail.DeleteAsync(m.Id);
        Remove(m);
    });

    public Task ArchiveAsync(MessageItem? message) => RunAsync(message, async m =>
    {
        // The message's own folder: in search results that need not be the folder open in the pane.
        if (await mail.Store.GetFolderAsync(m.FolderId) is not { } folder) return;
        var archive = (await mail.GetFoldersAsync(folder.AccountId))
            .FirstOrDefault(f => f.Role is FolderRole.Archive or FolderRole.All);
        if (archive is null)
        {
            ErrorMessage = "This account has no Archive folder.";
            return;
        }

        if (archive.Id == folder.Id) return;
        await mail.MoveAsync(m.Id, archive.Id);
        Remove(m);
    });

    /// <summary>Takes a message out of the list; if it was open, the next one opens.</summary>
    private void Remove(MessageItem message)
    {
        var index = Messages.IndexOf(message);
        if (index < 0) return;
        if (_markReadOnLeave?.Id == message.Id) _markReadOnLeave = null; // moved or deleted: nothing to mark
        var wasOpen = ReferenceEquals(message, SelectedMessage);
        Messages.RemoveAt(index);
        if (wasOpen) SelectedMessage = Messages.Count == 0 ? null : Messages[Math.Min(index, Messages.Count - 1)];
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
    }
}
