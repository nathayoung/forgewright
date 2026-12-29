using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moth.Core;
using Moth.Core.Mail;
using Moth.Core.Model;
using Moth.Models;

namespace Moth.ViewModels;

/// <summary>Drives the message list and reading pane for one folder. Each feature has its own MailListViewModel.&lt;Feature&gt;.cs.</summary>
public sealed partial class MailListViewModel(MailService mail, Services.AppSettings settings, Core.Calendar.CalendarService calendar)
    : ObservableObject
{
    /// <summary>How many messages the list starts with, and how many more each time its end comes near (LoadMoreAsync).</summary>
    private const int PageSize = 300;

    /// <summary>Counts list changes (folder opened, search run), so a slow load can tell it is out of date.</summary>
    private int _listVersion;

    /// <summary>Counts message actions (read, flag, move, delete) as they start and finish, so a refresh never puts back what they changed.</summary>
    private int _actionsDone;

    /// <summary>The folders in the pane by id; search uses it for each result's account and color.</summary>
    public Func<IReadOnlyDictionary<long, FolderItem>>? FolderLookup { get; set; }

    /// <summary>Raised when a message was pinned, snoozed or brought back, so the folder pane's Snoozed count follows.</summary>
    public event EventHandler? MarksChanged;

    /// <summary>Pin and snooze marks by account and key, as of the last list load.</summary>
    private Dictionary<(Guid, string), MessageMark> _marks = [];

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
    [NotifyCanExecuteChangedFor(nameof(TogglePinCommand))]
    public partial MessageItem? SelectedMessage { get; set; }

    public bool HasSelection => SelectedMessage is not null;

    /// <summary>The open message is a draft (in a Drafts folder, or marked as one): it gets an Edit draft button.</summary>
    public bool IsDraftOpen => ReadingMessage is { } m &&
                               (m.Summary.Flags.HasFlag(MessageFlags.Draft) || Folder?.Role == FolderRole.Drafts && !IsSearching);

    public bool HasNoSelection => SelectedMessage is null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    public partial bool IsEmpty { get; set; }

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
        _limit = PageSize;
        _serverResults.Clear();
        ServerSearchStatus = string.Empty;
        OnPropertyChanged(nameof(IsSearching));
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
        foreach (var row in rows) Messages.Add(NewItem(row));
        IsEmpty = Messages.Count == 0;
        Services.StartupTimer.MarkWhenDrawn(Services.StartupTimer.Inbox);
    }

    private static MessageItem NewItem(Row row) => new(row.Summary, row.Folder.AccountBrush, row.Folder.AccountEmail, row.Members)
    {
        IsPinned = row.Pinned,
        SnoozedUntil = row.SnoozedUntil,
        SortDate = row.SortDate,
    };

    /// <summary>One list row: a message (or the newest of a conversation), its folder, and what Moth marked on it.</summary>
    private sealed record Row(MessageSummary Summary, FolderItem Folder, IReadOnlyList<MessageSummary> Members, bool Pinned,
        DateTimeOffset? SnoozedUntil, DateTimeOffset SortDate);

    /// <summary>
    /// The rows for the open folder or search: snoozed mail left out, conversations grouped (when on), pinned rows
    /// first, then newest first (a message back from snooze counts as new).
    /// </summary>
    private async Task<IReadOnlyList<Row>> FetchAsync()
    {
        IReadOnlyList<Row> rows;
        int actions;
        do
        {
            actions = _actionsDone;
            rows = await FetchOnceAsync();
        }
        while (actions != _actionsDone); // a message was read, moved or deleted during the read: what was read is old
        return rows;
    }

    private async Task<IReadOnlyList<Row>> FetchOnceAsync()
    {
        var now = DateTimeOffset.UtcNow;
        _marks = (await mail.GetMarksAsync()).ToDictionary(m => (m.AccountId, m.Key));
        MessageMark? MarkOf(MessageSummary m, FolderItem f) =>
            _marks.GetValueOrDefault((f.AccountId, MessageMark.KeyFor(m)));

        if (Folder is { IsSnoozedFolder: true } && !IsSearching)
        {
            _hasMore = false;
            return await FetchSnoozedAsync(now);
        }

        var raw = (await FetchRawAsync())
            .Where(r => !_leaving.Contains(r.Summary.Id))
            .Select(r => (Summary: WithPending(r.Summary), r.Folder))
            .Where(r => MarkOf(r.Summary, r.Folder) is not { } mark || !mark.IsSnoozed(now))
            .ToList();
        var folderOf = raw.GroupBy(r => r.Summary.Id).ToDictionary(g => g.Key, g => g.First().Folder);

        IEnumerable<(MessageSummary Latest, IReadOnlyList<MessageSummary> Members)> groups =
            settings.ConversationView && !IsSearching
                ? raw.GroupBy(r => r.Folder.AccountId)
                    .SelectMany(account => Conversations.Group(account.Select(r => r.Summary)))
                    .Select(c => (c.Latest, c.Messages))
                : raw.Select(r => (r.Summary, (IReadOnlyList<MessageSummary>)[r.Summary]));

        return groups
            .Select(g =>
            {
                var folder = folderOf[g.Latest.Id];
                var marks = g.Members.Select(m => MarkOf(m, folderOf[m.Id])).ToList();
                var sortDate = g.Members.Zip(marks)
                    .Select(x => x.Second?.WokeUtc is { } woke && woke > x.First.Date ? woke : x.First.Date)
                    .Max();
                return new Row(g.Latest, folder, g.Members, marks.Any(m => m?.Pinned == true), null, sortDate);
            })
            .OrderByDescending(r => r.Pinned)
            .ThenByDescending(r => r.SortDate)
            .ToList();
    }

    /// <summary>Every snoozed message, soonest back first.</summary>
    private async Task<IReadOnlyList<Row>> FetchSnoozedAsync(DateTimeOffset now)
    {
        var folders = FolderLookup?.Invoke() ?? new Dictionary<long, FolderItem>();
        var rows = new List<Row>();
        foreach (var mark in _marks.Values.Where(m => m.IsSnoozed(now)).OrderBy(m => m.SnoozedUntilUtc))
        {
            var copies = await mail.Store.FindByMarkKeyAsync(mark.AccountId, mark.Key);
            var copy = copies
                .Where(c => folders.ContainsKey(c.FolderId) && !_leaving.Contains(c.Id))
                .OrderBy(c => folders[c.FolderId].Role == FolderRole.Inbox ? 0 : 1)
                .FirstOrDefault();
            if (copy is null || !Filter.Matches(copy)) continue;
            copy = WithPending(copy);
            rows.Add(new Row(copy, folders[copy.FolderId], [copy], mark.Pinned, mark.SnoozedUntilUtc, copy.Date));
        }

        return rows;
    }

    /// <summary>The messages of the open folder or search, each with the folder it is in.</summary>
    private async Task<IReadOnlyList<(MessageSummary Summary, FolderItem Folder)>> FetchRawAsync()
    {
        if (_searchQuery is { } query)
        {
            var folders = FolderLookup?.Invoke() ?? new Dictionary<long, FolderItem>();
            var limit = _limit;
            var found = await mail.Store.SearchAsync(null, query, limit * 2, filter: Filter);
            _hasMore = found.Count == limit * 2;
            var rows = new List<(MessageSummary, FolderItem)>();
            var seen = new Dictionary<(Guid, string), int>();
            foreach (var summary in found)
            {
                // Hidden folders (not in the pane) are left out.
                if (!folders.TryGetValue(summary.FolderId, out var folder)) continue;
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
                if (rows.Count < limit) continue;
                _hasMore = true;
                break;
            }

            // What "Search older mail on the server" found (it may not hold the words in its downloaded part).
            var have = rows.Select(r => r.Item1.Id).ToHashSet();
            foreach (var id in _serverResults)
            {
                if (have.Contains(id) || await mail.Store.GetMessageAsync(id) is not { } extra) continue;
                if (!folders.TryGetValue(extra.FolderId, out var folder) || !Filter.Matches(extra)) continue;
                if (extra.MessageId is { Length: > 0 } mid && seen.ContainsKey((folder.AccountId, mid))) continue;
                rows.Add((extra, folder));
            }

            return rows.OrderByDescending(r => r.Item1.Date).ToList();
        }

        if (Folder is { IsAllInboxes: true })
        {
            // Every account's inbox, newest first across all of them.
            var inboxes = (FolderLookup?.Invoke().Values ?? [])
                .Where(f => f.Role == FolderRole.Inbox && !f.IsAllInboxes)
                .ToList();
            var rows = new List<(MessageSummary, FolderItem)>();
            var limit = _limit;
            foreach (var inbox in inboxes)
                rows.AddRange((await mail.GetMessagesAsync(inbox.Id, Filter, limit)).Select(s => (s, inbox)));

            _hasMore = rows.Count >= limit;
            AddReturning(rows, inboxes);
            return rows.OrderByDescending(r => r.Item1.Date).Take(limit).ToList();
        }

        if (Folder is { } open)
        {
            var limit = _limit;
            var messages = await mail.GetMessagesAsync(open.Id, Filter, limit);
            _hasMore = messages.Count == limit;
            var rows = messages.Select(s => (s, open)).ToList();
            AddReturning(rows, [open]);
            return rows;
        }

        return [];
    }

    /// <summary>Adds the messages Undo is bringing back to these folders, unless the cache has them again already.</summary>
    private void AddReturning(List<(MessageSummary Summary, FolderItem Folder)> rows, IReadOnlyList<FolderItem> folders)
    {
        foreach (var message in _returning)
        {
            if (folders.FirstOrDefault(f => f.Id == message.FolderId) is not { } folder || !Filter.Matches(message)) continue;
            if (!rows.Any(r => r.Folder.Id == folder.Id && r.Summary.MessageId == message.MessageId)) rows.Add((message, folder));
        }
    }

    /// <summary>Re-reads the open folder or search after a sync, keeping the selection and scroll position.</summary>
    public async Task RefreshAsync()
    {
        if (Folder is null && !IsSearching) return;
        var version = _listVersion;
        var fresh = await FetchAsync();
        if (version != _listVersion) return; // the user moved to another folder or search meanwhile

        // A row is the same row if it shares a message with it (a conversation that got a reply keeps its row).
        // Mail that Undo brought back has a new id, so its Message-ID says which row it was.
        var byMember = new Dictionary<long, MessageItem>();
        var byMessageId = new Dictionary<(long, string), MessageItem>();
        foreach (var item in Messages)
        {
            foreach (var m in item.Members)
            {
                byMember.TryAdd(m.Id, item);
                if (m.MessageId is { Length: > 0 } mid) byMessageId.TryAdd((m.FolderId, mid), item);
            }
        }

        MessageItem? RowOf(MessageSummary m) => byMember.GetValueOrDefault(m.Id)
            ?? (m.MessageId is { Length: > 0 } mid ? byMessageId.GetValueOrDefault((m.FolderId, mid)) : null);
        var matched = new Dictionary<Row, MessageItem>();
        var used = new HashSet<MessageItem>();
        foreach (var row in fresh)
        {
            var existing = row.Members.Select(RowOf).FirstOrDefault(i => i is not null && !used.Contains(i));
            if (existing is null) continue;
            matched[row] = existing;
            used.Add(existing);
        }

        // Drop rows that are gone, then walk the new order, reusing rows that are still there.
        for (var i = Messages.Count - 1; i >= 0; i--)
        {
            if (!used.Contains(Messages[i]))
            {
                if (ReferenceEquals(Messages[i], SelectedMessage)) SelectedMessage = null;
                Messages.RemoveAt(i);
            }
        }

        for (var i = 0; i < fresh.Count; i++)
        {
            var row = fresh[i];
            if (matched.TryGetValue(row, out var existing))
            {
                existing.Update(row.Summary, row.Members);
                existing.AccountBrush = row.Folder.AccountBrush;
                existing.IsPinned = row.Pinned;
                existing.SnoozedUntil = row.SnoozedUntil;
                existing.SortDate = row.SortDate;
                if (!ReferenceEquals(Messages[i], existing)) Messages.Move(Messages.IndexOf(existing), i);
                if (ReferenceEquals(existing, SelectedMessage)) _ = RefreshConversationAsync(existing);
            }
            else
            {
                Messages.Insert(i, NewItem(row));
            }
        }

        IsEmpty = Messages.Count == 0;
    }

    partial void OnSelectedMessageChanged(MessageItem? oldValue, MessageItem? newValue)
    {
        if (oldValue?.Id == newValue?.Id && newValue is not null) return;
        ConversationMessages.Clear();
        if (newValue is null)
        {
            ShowReading(null);
            return;
        }

        // A conversation opens on its oldest unread message, else its newest.
        var first = newValue.Members.Where(m => !m.IsRead).OrderBy(m => m.Date).FirstOrDefault() ?? newValue.Summary;
        ShowReading(first.Id == newValue.Id ? newValue : new MessageItem(first, newValue.AccountBrush, newValue.AccountEmail));
        _ = RefreshConversationAsync(newValue);
    }
}
