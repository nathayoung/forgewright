using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinUIMail.Core;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Appearance;
using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;
using WinUIMail.Core.Sending;
using WinUIMail.Models;

namespace WinUIMail.ViewModels;

/// <summary>Drives the message list and reading pane for one folder.</summary>
public sealed partial class MailListViewModel(MailService mail, Services.AppSettings settings, Core.Calendar.CalendarService calendar)
    : ObservableObject
{
    /// <summary>How many messages the list starts with, and how many more each time its end comes near (LoadMoreAsync).</summary>
    private const int PageSize = 300;

    private CancellationTokenSource? _bodyLoad;

    /// <summary>Set to "when I move to another message": the open unread message, marked read once the person leaves it.</summary>
    private MessageItem? _markReadOnLeave;

    /// <summary>Counts list changes (folder opened, search run), so a slow load can tell it is out of date.</summary>
    private int _listVersion;

    /// <summary>Counts finished message actions (read, flag, move, delete), so a refresh never puts back what they changed.</summary>
    private int _actionsDone;

    /// <summary>The words being searched for, or null when a folder is shown.</summary>
    private string? _searchQuery;

    /// <summary>The folders in the pane by id; search uses it for each result's account and color.</summary>
    public Func<IReadOnlyDictionary<long, FolderItem>>? FolderLookup { get; set; }

    public bool IsSearching => _searchQuery is not null;

    /// <summary>Raised when a message was pinned, snoozed or brought back, so the folder pane's Snoozed count follows.</summary>
    public event EventHandler? MarksChanged;

    /// <summary>Pin and snooze marks by account and key, as of the last list load.</summary>
    private Dictionary<(Guid, string), MessageMark> _marks = [];

    /// <summary>Messages the server search found for the current search (ids), shown with the local results.</summary>
    private readonly List<long> _serverResults = [];

    /// <summary>"Search older mail on the server" is running.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchServerCommand))]
    public partial bool IsSearchingServer { get; set; }

    /// <summary>What the server search found, such as "Found 12 more on the server".</summary>
    [ObservableProperty]
    public partial string ServerSearchStatus { get; set; } = string.Empty;

    /// <summary>Searches every account's mail server for the words, and adds what it finds to the results.</summary>
    [RelayCommand(CanExecute = nameof(CanSearchServer))]
    private async Task SearchServerAsync()
    {
        if (_searchQuery is not { } query) return;
        var version = _listVersion;
        IsSearchingServer = true;
        ServerSearchStatus = "Searching your mail servers\u2026";
        try
        {
            var shown = Messages.SelectMany(m => m.Members).Select(m => m.Id).ToHashSet();
            var result = await mail.SearchServerAsync(query);
            if (version != _listVersion) return;
            var folders = FolderLookup?.Invoke() ?? new Dictionary<long, FolderItem>();
            var added = result.Messages.Where(m => folders.ContainsKey(m.FolderId) && !shown.Contains(m.Id)).ToList();
            _serverResults.AddRange(added.Select(m => m.Id));
            await RefreshAsync();
            var newCount = Messages.SelectMany(m => m.Members).Count(m => !shown.Contains(m.Id));
            ServerSearchStatus = (newCount, result.Problems.Count) switch
            {
                (0, 0) => "Nothing more on the server.",
                (0, _) => "Couldn't search every server: " + string.Join("; ", result.Problems),
                (1, 0) => "Found 1 more on the server.",
                (_, 0) => $"Found {newCount} more on the server.",
                _ => $"Found {newCount} more. Some servers couldn't be searched: " + string.Join("; ", result.Problems),
            };
        }
        catch (Exception ex)
        {
            ServerSearchStatus = $"Couldn't search the server. {MailErrorMessages.Describe(ex)}";
        }
        finally
        {
            IsSearchingServer = false;
        }
    }

    private bool CanSearchServer() => !IsSearchingServer;

    /// <summary>Shows one row per conversation (Settings > Reading, or the View menu).</summary>
    public bool ConversationView => settings.ConversationView;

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

    partial void OnFilterChanged(MessageFilter value)
    {
        _limit = PageSize;
        _ = RefreshAsync();
    }

    /// <summary>Conversation view turned on or off: the list regroups.</summary>
    public void ConversationViewChanged()
    {
        OnPropertyChanged(nameof(ConversationView));
        if (_searchQuery is { } query) _ = SearchAsync(query);
        else _ = LoadFolderAsync(Folder);
    }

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

    /// <summary>The person allowed the open message's pictures to load from the sender's server.</summary>
    [ObservableProperty]
    public partial bool ImagesAllowed { get; set; }

    /// <summary>Light or dark for the open message alone; the next message sets it when it has loaded.</summary>
    [ObservableProperty]
    public partial MessageTheme MessageTheme { get; set; }

    /// <summary>"Show in light" and "Show in dark": just the open message, remembered.</summary>
    public async Task SetMessageThemeAsync(MessageTheme theme)
    {
        if (ReadingMessage is not { } message) return;
        try
        {
            await mail.SetMessageThemeAsync(message.Id, theme);
            if (ReadingMessage?.Id == message.Id) MessageTheme = theme;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Couldn't change this message's colors. {MailErrorMessages.Describe(ex)}";
        }
    }

    /// <summary>"Show pictures" and "Block again" above the open message: just that message, remembered.</summary>
    public async Task SetImagesAllowedAsync(bool allowed)
    {
        if (ReadingMessage is not { } message) return;
        try
        {
            await mail.SetImagesAllowedAsync(message.Id, allowed);
            if (ReadingMessage?.Id == message.Id) ImagesAllowed = allowed;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Couldn't change this message's pictures. {MailErrorMessages.Describe(ex)}";
        }
    }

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

    /// <summary>
    /// Shows the downloaded messages of every account that contain all the words in
    /// <paramref name="query"/>, newest first. Gmail keeps a message in Inbox and All Mail at once;
    /// such copies show once.
    /// </summary>
    public async Task SearchAsync(string query)
    {
        var version = ++_listVersion;
        if (_searchQuery != query) _serverResults.Clear();
        _searchQuery = query;
        _limit = PageSize;
        ServerSearchStatus = string.Empty;
        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(FolderName));
        OnPropertyChanged(nameof(EmptyText));
        SelectedMessage = null;
        ErrorMessage = null;

        var rows = await FetchAsync();
        if (version != _listVersion) return;
        Messages.Clear();
        foreach (var row in rows) Messages.Add(NewItem(row));
        IsEmpty = Messages.Count == 0;
    }

    /// <summary>One list row: a message (or the newest of a conversation), its folder, and what Moth marked on it.</summary>
    private sealed record Row(MessageSummary Summary, FolderItem Folder, IReadOnlyList<MessageSummary> Members, bool Pinned,
        DateTimeOffset? SnoozedUntil, DateTimeOffset SortDate);

    /// <summary>
    /// The rows for the open folder or search: snoozed mail left out, conversations grouped (when on), pinned rows
    /// first, then newest first (a message back from snooze counts as new).
    /// </summary>
    private async Task<IReadOnlyList<Row>> FetchAsync()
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
                .Where(c => folders.ContainsKey(c.FolderId))
                .OrderBy(c => folders[c.FolderId].Role == FolderRole.Inbox ? 0 : 1)
                .FirstOrDefault();
            if (copy is null || !Filter.Matches(copy)) continue;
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
            return rows.OrderByDescending(r => r.Item1.Date).Take(limit).ToList();
        }

        if (Folder is { } open)
        {
            var limit = _limit;
            var messages = await mail.GetMessagesAsync(open.Id, Filter, limit);
            _hasMore = messages.Count == limit;
            return messages.Select(s => (s, open)).ToList();
        }

        return [];
    }

    /// <summary>Re-reads the open folder or search after a sync, keeping the selection and scroll position.</summary>
    public async Task RefreshAsync()
    {
        if (Folder is null && !IsSearching) return;
        var version = _listVersion;
        IReadOnlyList<Row> fresh;
        int actions;
        do
        {
            actions = _actionsDone;
            fresh = await FetchAsync();
            if (version != _listVersion) return; // the user moved to another folder or search meanwhile
        }
        while (actions != _actionsDone); // a message was read, moved or deleted during the read: what was read is old

        // A row is the same row if it shares a message with it (a conversation that got a reply keeps its row).
        var byMember = new Dictionary<long, MessageItem>();
        foreach (var item in Messages)
            foreach (var m in item.Members) byMember.TryAdd(m.Id, item);
        var matched = new Dictionary<Row, MessageItem>();
        var used = new HashSet<MessageItem>();
        foreach (var row in fresh)
        {
            var existing = row.Members.Select(m => byMember.GetValueOrDefault(m.Id)).FirstOrDefault(i => i is not null && !used.Contains(i));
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

    /// <summary>
    /// The message shown in the reading pane: the selected row's message, or another message of its conversation
    /// picked from the list above the text. Reply, forward and Save as act on it; Delete and Archive act on the row.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDraftOpen))]
    public partial MessageItem? ReadingMessage { get; set; }

    /// <summary>The open conversation, oldest first (also your replies in Sent); empty for a single message.</summary>
    public ObservableCollection<MessageItem> ConversationMessages { get; } = [];

    /// <summary>Raised after <see cref="ConversationMessages"/> is refilled.</summary>
    public event EventHandler? ConversationChanged;

    /// <summary>Picking a message in the conversation list: shows it in the reading pane.</summary>
    public void ShowInConversation(MessageItem message)
    {
        if (ReadingMessage?.Id == message.Id) return;
        ShowReading(message);
    }

    private void ShowReading(MessageItem? message)
    {
        if (_markReadOnLeave is { } left && left.Id != message?.Id)
        {
            _markReadOnLeave = null;
            _ = SetReadAsync(Current(left), true);
        }

        ReadingMessage = message;
        _ = LoadBodyAsync(message);
    }

    /// <summary>Fills the conversation list for the selected row: its messages plus related ones from other folders (Sent).</summary>
    private async Task RefreshConversationAsync(MessageItem row)
    {
        try
        {
            IReadOnlyList<MessageSummary> related = settings.ConversationView
                ? await mail.GetConversationAsync(row.Summary.Id)
                : [];
            if (!ReferenceEquals(SelectedMessage, row)) return;
            var all = row.Members.Concat(related)
                .GroupBy(m => m.MessageId is { Length: > 0 } id ? id : "#" + m.Id)
                .Select(g => g.OrderBy(m => row.Contains(m.Id) ? 0 : 1).First())
                .OrderBy(m => m.Date)
                .ToList();
            ConversationMessages.Clear();
            if (all.Count > 1)
            {
                foreach (var m in all)
                {
                    ConversationMessages.Add(ReadingMessage?.Id == m.Id
                        ? ReadingMessage
                        : new MessageItem(m, row.AccountBrush, row.AccountEmail));
                }
            }

            ConversationChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"WinUIMail: couldn't load the conversation: {ex}");
        }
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

    /// <summary>The open message's mailing list, when it says how to unsubscribe.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUnsubscribe))]
    public partial UnsubscribeInfo? Unsubscribe { get; set; }

    public bool CanUnsubscribe => Unsubscribe is not null;

    /// <summary>The meeting invitation in the open message, if any.</summary>
    [ObservableProperty]
    public partial CalendarInvite? Invite { get; set; }

    /// <summary>What happened after answering the invitation, such as "You accepted."</summary>
    [ObservableProperty]
    public partial string InviteStatus { get; set; } = string.Empty;

    /// <summary>The open message's attachments, in order (the index is what <see cref="MailService.GetAttachmentAsync"/> takes).</summary>
    public ObservableCollection<AttachmentInfo> Attachments { get; } = [];

    /// <summary>Raised after the open message's body (and its extras: attachments, invitation, unsubscribe) is in.</summary>
    public event EventHandler? BodyLoaded;

    private async Task LoadBodyAsync(MessageItem? message)
    {
        _bodyLoad?.Cancel();
        _markedByHand = null;
        BodyText = null;
        BodyHtml = null;
        ImagesAllowed = false;
        AttachmentNames = string.Empty;
        Attachments.Clear();
        Unsubscribe = null;
        Invite = null;
        InviteStatus = string.Empty;
        if (message is null)
        {
            MessageTheme = MessageTheme.App;
            IsLoadingBody = false;
            BodyLoaded?.Invoke(this, EventArgs.Empty);
            return;
        }

        var cts = _bodyLoad = new CancellationTokenSource();
        IsLoadingBody = true;
        try
        {
            // Downloads the body the first time; after that it comes from the cache.
            var body = await mail.GetBodyAsync(message.Id, cts.Token);
            var imagesAllowed = body.HtmlBody is not null && await mail.GetImagesAllowedAsync(message.Id, cts.Token);
            var theme = await mail.GetMessageThemeAsync(message.Id, cts.Token);
            if (cts.IsCancellationRequested) return;

            MessageTheme = theme;
            ImagesAllowed = imagesAllowed;
            BodyHtml = body.HtmlBody;
            BodyText = body.TextBody ?? (body.HtmlBody is null ? "(This message has no text.)" : null);
            AttachmentNames = string.Join(", ", body.Attachments.Select(a => a.FileName));
            foreach (var a in body.Attachments) Attachments.Add(a);
            Unsubscribe = body.Unsubscribe;
            Invite = CalendarInvite.Parse(body.InviteIcs);
            if (await mail.Store.GetMessageAsync(message.Id) is { Preview: { } preview })
            {
                message.Preview = Core.Sync.Previews.Clean(preview);
            }

            BodyLoaded?.Invoke(this, EventArgs.Empty);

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
                BodyLoaded?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            if (ReferenceEquals(_bodyLoad, cts)) IsLoadingBody = false;
        }
    }

    // ------------------------------------------------------------ unsubscribe, invitations, attachments

    /// <summary>Unsubscribes from the open message's mailing list. Returns a web page to open when the list only has one.</summary>
    public async Task<UnsubscribeResult?> UnsubscribeAsync()
    {
        if (ReadingMessage is not { } message) return null;
        ErrorMessage = null;
        try
        {
            return await mail.UnsubscribeAsync(message.Id);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Couldn't unsubscribe. {MailErrorMessages.Describe(ex)}";
            return null;
        }
    }

    /// <summary>
    /// Answers the open invitation. When the account's calendar is connected in Moth and has the event, the answer goes
    /// through the calendar (as in Outlook or Google Calendar); otherwise Moth emails the answer to the organizer.
    /// </summary>
    public async Task RespondToInviteAsync(InviteResponse response)
    {
        if (ReadingMessage is not { } message || Invite is not { } invite) return;
        ErrorMessage = null;
        InviteStatus = "Sending your answer\u2026";
        try
        {
            var folder = await mail.Store.GetFolderAsync(message.FolderId);
            var account = folder is null ? null : (await mail.GetAccountsAsync()).FirstOrDefault(a => a.Id == folder.AccountId);
            var answered = false;
            if (account is not null && calendar.Supports(account) &&
                await FindCalendarEventAsync(account.Id, invite) is { } existing)
            {
                await calendar.RespondAsync(account, existing, response switch
                {
                    InviteResponse.Accept => Core.Calendar.EventResponse.Accepted,
                    InviteResponse.Tentative => Core.Calendar.EventResponse.Tentative,
                    _ => Core.Calendar.EventResponse.Declined,
                });
                answered = true;
            }

            if (!answered) await mail.RespondToInviteAsync(message.Id, response);
            InviteStatus = response switch
            {
                InviteResponse.Accept => "You accepted. The organizer has been told.",
                InviteResponse.Tentative => "You said maybe. The organizer has been told.",
                _ => "You declined. The organizer has been told.",
            };
        }
        catch (Exception ex)
        {
            InviteStatus = string.Empty;
            ErrorMessage = $"Couldn't answer the invitation. {MailErrorMessages.Describe(ex)}";
        }
    }

    /// <summary>The event in the account's calendar copy that this invitation is for (same title and start).</summary>
    private async Task<Core.Calendar.CalendarEvent?> FindCalendarEventAsync(Guid accountId, CalendarInvite invite)
    {
        var calendars = (await calendar.GetCalendarsAsync()).Where(c => c.AccountId == accountId).Select(c => c.Id).ToHashSet();
        if (calendars.Count == 0) return null;
        var events = await calendar.Store.GetEventsAsync(invite.StartUtc.AddHours(-1), invite.EndUtc.AddHours(1), visibleOnly: false);
        return events.FirstOrDefault(e => calendars.Contains(e.CalendarId) &&
                                          string.Equals(e.Title.Trim(), invite.Title.Trim(), StringComparison.CurrentCultureIgnoreCase) &&
                                          Math.Abs((e.StartUtc - invite.StartUtc).TotalMinutes) < 1);
    }

    /// <summary>Downloads one attachment of the open message. Null (and a message shown) if it failed.</summary>
    public async Task<AttachmentData?> GetAttachmentAsync(int index)
    {
        if (ReadingMessage is not { } message) return null;
        ErrorMessage = null;
        try
        {
            return await mail.GetAttachmentAsync(message.Id, index);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Couldn't download the attachment. {MailErrorMessages.Describe(ex)}";
            return null;
        }
    }

    // ------------------------------------------------------------ message actions
    // The commands act on the open row; the list's right-click menu, hover buttons, swipes and keyboard shortcuts call
    // the methods below with any row, without opening it. A conversation row acts on every message in it.

    // With several rows selected (Ctrl/Shift+click, Ctrl+A), the commands act on all of them.

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task ToggleFlagAsync() => ToggleFlagRowsAsync(SelectedMessage);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task ToggleReadAsync() => ToggleReadRowsAsync(SelectedMessage);

    /// <summary>Moves the message to Trash (or deletes it for good when it is already in Trash).</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task DeleteAsync() => ForEachAsync(SelectedMessage, DeleteAsync);

    /// <summary>Moves the message to the account's Archive folder, if the server has one.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task ArchiveAsync() => ForEachAsync(SelectedMessage, ArchiveAsync);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task TogglePinAsync() => TogglePinRowsAsync(SelectedMessage);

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

    // ------------------------------------------------------------ pin and snooze

    /// <summary>Pins the row to the top of its list, or unpins it.</summary>
    public Task TogglePinAsync(MessageItem? message) => RunAsync(message, async m =>
    {
        var pin = !m.IsPinned;
        if (pin) await mail.SetPinnedAsync(m.Summary.Id, true);
        else foreach (var member in m.Members) await mail.SetPinnedAsync(member.Id, false);
        m.IsPinned = pin;
        await RefreshAsync();
    });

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
