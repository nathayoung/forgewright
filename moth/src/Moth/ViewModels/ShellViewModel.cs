using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Moth.Core;
using Moth.Core.Accounts;
using Moth.Core.Appearance;
using Moth.Core.Model;
using Moth.Models;
using Moth.Services;

namespace Moth.ViewModels;

/// <summary>
/// Owns the accounts, the folder list in the navigation pane, the selected folder, and syncing.
/// Everything shown comes from the local cache, so the app opens instantly; a sync then pulls
/// changes from the servers and the lists refresh.
/// </summary>
public sealed partial class ShellViewModel : ObservableObject
{
    private readonly MailService _mail;
    private readonly AppSettings _settings;
    private bool _autoSyncStarted;
    private bool _refreshing;
    private bool _refreshAgain;
    private long _lastRefresh = -1000;
    private int _activeSyncs;
    private CancellationTokenSource? _searchDelay;

    /// <summary>Every folder of each account, containers included, as of the last pane rebuild.</summary>
    private readonly Dictionary<Guid, IReadOnlyList<MailFolder>> _accountFolders = [];

    public ShellViewModel(MailService mail, MailListViewModel mailList, AppSettings settings, PackagesViewModel packages,
        PeopleViewModel people, TasksViewModel tasks)
    {
        _mail = mail;
        Packages = packages;
        People = people;
        Tasks = tasks;
        _settings = settings;
        _settings.AccountColorChanged += async (_, _) => await RebuildNavAsync();
        MailList = mailList;
        MailList.FolderChanged += async (_, folderId) => await RefreshUnreadCountAsync(folderId);
        MailList.FolderLookup = () => FolderItems().Where(f => !f.IsVirtual).ToDictionary(f => f.Id);
        MailList.MarksChanged += async (_, _) => await RebuildNavAsync();
        _settings.ConversationViewChanged += (_, _) => MailList.ConversationViewChanged();
        Accounts.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasAccounts));
            if (_autoSyncStarted) UpdateWatchers();
        };
        _settings.MailCheckingChanged += (_, _) =>
        {
            _intervalChanged?.Cancel();
            UpdateWatchers();
        };
    }

    public MailListViewModel MailList { get; }

    /// <summary>Package tracking; after each mail check its new shipping emails are read.</summary>
    public PackagesViewModel Packages { get; }

    /// <summary>The People page (contacts); its button shows when it is turned on in Settings.</summary>
    public PeopleViewModel People { get; }

    /// <summary>The Tasks page (To Do, Google Tasks, flagged email); its button shows when it is turned on in Settings.</summary>
    public TasksViewModel Tasks { get; }

    public ObservableCollection<MailAccount> Accounts { get; } = [];

    public bool HasAccounts => Accounts.Count > 0;

    /// <summary>Unread messages in every account's Inbox: the number on the taskbar icon.</summary>
    public int InboxUnread { get; private set; }

    /// <summary>Raised with <see cref="InboxUnread"/> when it changes.</summary>
    public event EventHandler<int>? InboxUnreadChanged;

    private void UpdateInboxUnread()
    {
        var unread = FolderItems().Where(f => f.Role == FolderRole.Inbox && !f.IsVirtual).Sum(f => f.UnreadCount);
        if (unread == InboxUnread) return;
        InboxUnread = unread;
        InboxUnreadChanged?.Invoke(this, unread);
    }

    /// <summary>
    /// The account's color as "#RRGGBB". An account without one gets the first palette color
    /// no other account uses, and keeps it.
    /// </summary>
    public string ColorFor(MailAccount account)
    {
        if (_settings.GetAccountColor(account.Id) is { } saved) return saved;
        var inUse = Accounts.Where(a => a.Id != account.Id)
            .Select(a => _settings.GetAccountColor(a.Id))
            .OfType<string>();
        var color = AccountColors.PickUnused(inUse, Math.Max(0, Accounts.IndexOf(account))).Hex;
        _settings.SetAccountColor(account.Id, color, raiseChanged: false);
        return color;
    }

    public void SetAccountColor(MailAccount account, string hex) => _settings.SetAccountColor(account.Id, hex);

    /// <summary>
    /// Navigation pane items. One account: its folders. Several: "All inboxes" (a <see cref="FolderItem"/>),
    /// then an <see cref="AccountNavItem"/> per account holding its folders.
    /// </summary>
    public ObservableCollection<object> NavItems { get; } = [];

    /// <summary>Raised after <see cref="NavItems"/> is replaced, so the view can restore its selection.</summary>
    public event EventHandler? NavItemsRebuilt;

    [ObservableProperty]
    public partial FolderItem? SelectedFolder { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SyncAllCommand))]
    public partial bool IsSyncing { get; set; }

    /// <summary>Short status for the sync button's tooltip, such as "Syncing Inbox".</summary>
    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>The account <see cref="ErrorMessage"/> is about, when signing in to it again should fix it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsSignIn))]
    public partial MailAccount? SignInAccount { get; set; }

    public bool NeedsSignIn => SignInAccount is not null;

    partial void OnErrorMessageChanged(string? value) => SignInAccount = null;

    /// <summary>The search box. Typing searches the downloaded mail of every account; clearing it goes back to the folder.</summary>
    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    partial void OnSearchTextChanged(string value) => _ = SearchSoonAsync(value);

    /// <summary>Waits for a pause in typing, then searches (or goes back to the folder when the box is empty).</summary>
    private async Task SearchSoonAsync(string text)
    {
        _searchDelay?.Cancel();
        var cts = _searchDelay = new CancellationTokenSource();
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await RunSearchAsync(text);
    }

    /// <summary>Enter in the search box: searches straight away.</summary>
    public Task SearchNowAsync(string text)
    {
        _searchDelay?.Cancel();
        return RunSearchAsync(text);
    }

    private async Task RunSearchAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            if (MailList.IsSearching) await MailList.LoadFolderCommand.ExecuteAsync(SelectedFolder);
            return;
        }

        await MailList.SearchAsync(text.Trim());
    }

    /// <summary>Loads accounts and folders from the cache, then starts a sync.</summary>
    [RelayCommand]
    private async Task LoadAsync()
    {
        var accounts = await _mail.GetAccountsAsync();
        Accounts.Clear();
        foreach (var account in accounts)
        {
            Accounts.Add(account);
        }

        await RebuildNavAsync();
        SelectedFolder ??= FirstInbox();

        // Checking mail waits until the Inbox is listed, so it never holds that up. (A failed load reports itself.)
        if (MailList.LoadFolderCommand.ExecutionTask is { } loading)
        {
            await loading.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }

        DispatcherQueue.GetForCurrentThread().TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (HasAccounts) _ = SyncAllAsync();
            StartAutoSync();
        });
    }

    /// <summary>Checks every account for new mail.</summary>
    [RelayCommand(CanExecute = nameof(CanSync))]
    private Task SyncAllAsync() => IsSyncing ? Task.CompletedTask : SyncAsync(Accounts.ToList());

    private bool CanSync() => !IsSyncing;

    /// <summary>Called after the add-account dialog saved a new account: shows it and downloads its mail.</summary>
    public async Task OnAccountAddedAsync(MailAccount account)
    {
        // Signing in again to an existing account (to renew its access) hands back the same account.
        // (its server settings may have changed).
        var known = Accounts.FirstOrDefault(a => a.Id == account.Id);
        if (known is null) Accounts.Add(account);
        else if (known != account) Accounts[Accounts.IndexOf(known)] = account;
        await RebuildNavAsync();
        await SyncAsync([account]);
        SelectedFolder = FolderItems().FirstOrDefault(f => f.AccountId == account.Id && f.Role == FolderRole.Inbox)
            ?? SelectedFolder ?? FirstInbox();
    }

    private async Task SyncAsync(IReadOnlyList<MailAccount> accounts)
    {
        _activeSyncs++;
        IsSyncing = true;
        List<string> errors;
        MailAccount? signIn;
        try
        {
            // All accounts at once: each has its own server, so a slow one doesn't hold up the others.
            var problems = await Task.WhenAll(accounts.Select(async account =>
            {
                try
                {
                    await SyncOneAsync(account);
                    _ = DownloadAheadAsync(account.Id);
                    return (Account: account, Problem: (Exception?)null);
                }
                catch (Exception ex)
                {
                    return (Account: account, Problem: ex);
                }
            }));
            errors = problems.Where(p => p.Problem is not null)
                .Select(p => $"{p.Account.EmailAddress}: {MailErrorMessages.Describe(p.Problem!, p.Account)}").ToList();
            signIn = problems.FirstOrDefault(p => p.Problem is { } ex && MailErrorMessages.NeedsSignIn(ex)).Account;
        }
        finally
        {
            IsSyncing = --_activeSyncs > 0;
        }

        StartupTimer.Mark(StartupTimer.Sync);

        StatusText = errors.Count == 0 ? $"Last checked at {DateTime.Now:t}" : "Some accounts couldn't be checked";
        ErrorMessage = errors.Count == 0 ? null : string.Join("\n", errors);
        SignInAccount = signIn;
        await RefreshFromCacheAsync();

        // Find packages in the new mail (only if turned on in Settings).
        _ = Packages.ScanAsync(userAsked: false);
    }

    /// <summary>
    /// Shows an email from the Packages page: opens its folder and selects it when it's among the
    /// messages listed. Returns false if the email is no longer in the cache (deleted or moved).
    /// </summary>
    public async Task<bool> OpenMessageAsync(long messageId)
    {
        var summary = await _mail.Store.GetMessageAsync(messageId);
        if (summary is null || FolderItems().FirstOrDefault(f => f.Id == summary.FolderId && !f.IsVirtual) is not { } folder)
        {
            return false;
        }

        if (SelectedFolder?.Id != folder.Id) SelectedFolder = folder;
        if (MailList.LoadFolderCommand.ExecutionTask is { } loading) await loading;
        if (MailList.Messages.FirstOrDefault(m => m.Contains(messageId)) is { } item) MailList.SelectedMessage = item;
        return true;
    }

    /// <summary>Removes the account, its cached mail and its saved password. Nothing changes on the server.</summary>
    public async Task RemoveAccountAsync(MailAccount account)
    {
        await _mail.RemoveAccountAsync(account.Id);
        Accounts.Remove(account);
        _settings.RemoveAccountColor(account.Id);
        if (SelectedFolder?.AccountId == account.Id)
        {
            SelectedFolder = null;
        }

        await RebuildNavAsync();
        SelectedFolder ??= FirstInbox();
    }

    partial void OnSelectedFolderChanged(FolderItem? oldValue, FolderItem? newValue)
    {
        // The nav list is rebuilt with new objects after a sync; same folder means nothing to reload.
        if (oldValue?.Id == newValue?.Id && newValue is not null)
        {
            MailList.FolderReplaced(newValue);
            return;
        }

        // Picking a folder ends a search. Its results stay only while the box has text.
        if (MailList.IsSearching && newValue is not null)
        {
            _searchDelay?.Cancel();
            SearchText = string.Empty;
            _searchDelay?.Cancel();
        }
        else if (MailList.IsSearching)
        {
            return; // a rebuild dropped the folder; keep showing the results
        }

        MailList.LoadFolderCommand.Execute(newValue);
    }

    private async Task SyncOneAsync(MailAccount account)
    {
        // Progress is reported before each folder starts, so the folder before it has finished.
        // Refreshing then lets the Inbox appear while the other folders are still downloading. Folders with nothing
        // new go by quickly, so this refreshes once a second at most; SyncAsync refreshes when all is done.
        var progress = new Progress<string>(async folder =>
        {
            StatusText = $"Syncing {account.EmailAddress}: {folder}";
            if (Environment.TickCount64 - _lastRefresh >= 1000) await RefreshFromCacheAsync();
        });

        // One Inbox check at a time per account, so a live update and this don't both report the same new mail. Only
        // while the Inbox itself is synced: new mail that arrives during the rest of the check comes in right away.
        Task sync;
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? problem = null;
        var gate = InboxGate(account.Id);
        var held = false;
        try
        {
            var inboxDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            sync = _mail.SyncAccountAsync(account.Id, progress, beforeInbox: async () =>
            {
                await gate.WaitAsync().ConfigureAwait(false);
                held = true;
            }, inboxDone: () => inboxDone.TrySetResult());
            if (await Task.WhenAny(inboxDone.Task, sync) == sync) await sync; // it may have failed before the Inbox

            try
            {
                // New mail in the Inbox: the rules run on it, then what's left gets a notification.
                var news = await _mail.ProcessNewMailAsync(account.Id);
                if (news.RuleProblems.Count > 0) throw new InvalidOperationException(string.Join(" ", news.RuleProblems));
                if (_settings.NewMailAlerts && !_settings.IsQuietNow) MailNotifier.ShowNewMail(news.Arrived, account.EmailAddress, _settings.MailNotificationButtons);
                if (news.Arrived.Count > 0 || news.ChangedByRules > 0) await RefreshFromCacheAsync();
            }
            catch (Exception ex)
            {
                // The other folders are still being checked: say what went wrong once that is done.
                problem = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
            }
        }
        finally
        {
            if (held) gate.Release();
        }

        await sync;
        problem?.Throw();
    }

    /// <summary>Downloads the newest Inbox mail in the background, so it opens at once (Settings > Notifications and background).</summary>
    private async Task DownloadAheadAsync(Guid accountId)
    {
        if (!_settings.DownloadAhead || Services.AppSettings.IsConnectionMetered()) return;
        try
        {
            // The list shows the first lines of what was downloaded.
            if (await _mail.DownloadAheadAsync(accountId) > 0) await RefreshFromCacheAsync();
        }
        catch (Exception ex)
        {
            // Only a head start: opening a message downloads it, and says so if that fails.
            System.Diagnostics.Debug.WriteLine($"Moth: downloading ahead failed: {ex.Message}");
        }
    }

    /// <summary>A button on a new-mail notification (all but Reply), without opening Moth.</summary>
    public async Task ActOnMessageAsync(long messageId, string action)
    {
        try
        {
            var summary = await _mail.Store.GetMessageAsync(messageId);
            if (summary is null) return;
            switch (action)
            {
                case NotificationButtons.Read: await _mail.SetReadAsync(messageId, true); break;
                case NotificationButtons.Archive:
                    if (!await _mail.MoveToArchiveAsync([messageId])) ErrorMessage = "This account has no Archive folder.";
                    break;
                case NotificationButtons.Delete: await _mail.DeleteAsync(messageId); break;
                case NotificationButtons.Flag: await _mail.SetFlaggedAsync(messageId, true); break;
                case NotificationButtons.Pin: await _mail.SetPinnedAsync(messageId, true); break;
                case NotificationButtons.Snooze:
                    await _mail.SnoozeAsync(messageId, new DateTimeOffset(Core.Mail.SnoozeTimes.Tomorrow(DateTime.Now)));
                    break;
                case NotificationButtons.Junk:
                    if (!await _mail.MoveToJunkAsync(messageId)) ErrorMessage = "This account has no Junk folder.";
                    break;
            }
            await RefreshFromCacheAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = MailErrorMessages.Describe(ex);
        }
    }

    /// <summary>Brings back snoozed messages whose time has come (checked every half minute while Moth runs).</summary>
    private async Task CheckSnoozesAsync()
    {
        try
        {
            var woken = await _mail.WakeSnoozedAsync();
            if (woken.Count == 0) return;
            MailNotifier.ShowWoken(woken);
            await RefreshFromCacheAsync();
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Checking snoozed mail");
        }
    }

    /// <summary>Re-reads folders, unread counts and the open message list from the cache.</summary>
    private async Task RefreshFromCacheAsync()
    {
        // Refreshes can be asked for while one is running; run once more at the end instead of overlapping.
        if (_refreshing)
        {
            _refreshAgain = true;
            return;
        }

        _refreshing = true;
        _lastRefresh = Environment.TickCount64;
        try
        {
            do
            {
                _refreshAgain = false;
                await RebuildNavAsync();
                SelectedFolder ??= FirstInbox();
                await MailList.RefreshAsync();
            }
            while (_refreshAgain);
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>After Settings > Rules > Run moved or changed mail: folder counts and the open list catch up.</summary>
    public async Task RefreshAfterRulesAsync()
    {
        await RebuildNavAsync();
        await MailList.RefreshAsync();
    }

    private readonly SemaphoreSlim _navGate = new(1, 1);

    /// <summary>Rebuilds the folder pane from the cache, one rebuild at a time so an older one never finishes last.</summary>
    private async Task RebuildNavAsync()
    {
        await _navGate.WaitAsync();
        try
        {
            await RebuildNavUnlockedAsync();
        }
        finally
        {
            _navGate.Release();
        }
    }

    private async Task RebuildNavUnlockedAsync()
    {
        var items = new List<object>();
        var several = Accounts.Count > 1;
        var allInboxes = several ? FolderItem.AllInboxes() : null;
        if (allInboxes is not null) items.Add(allInboxes);

        // "Snoozed", while anything is.
        var now = DateTimeOffset.UtcNow;
        var snoozed = Accounts.Count == 0 ? 0 : (await _mail.GetMarksAsync()).Count(m => m.IsSnoozed(now));
        if (snoozed > 0)
        {
            var snoozedItem = FolderItem.Snoozed();
            snoozedItem.UnreadCount = snoozed;
            items.Add(snoozedItem);
        }
        foreach (var account in Accounts.ToList())
        {
            var color = ColorFor(account);
            AccountNavItem? accountItem = null;
            if (several)
            {
                accountItem = new AccountNavItem(account.Id, account.EmailAddress, color,
                    _settings.GetAccountExpanded(account.Id), _settings.SetAccountExpanded);
                items.Add(accountItem);
            }

            var all = await _mail.GetFoldersAsync(account.Id);
            _accountFolders[account.Id] = all;
            var unread = await _mail.Store.GetUnreadCountsAsync(account.Id);
            var folders = all.Where(f => f.CanSelect).ToList();
            var byName = new Dictionary<string, FolderItem>(StringComparer.Ordinal);
            foreach (var folder in folders)
            {
                byName[folder.FullName] = new FolderItem(folder, account.EmailAddress, color)
                {
                    UnreadCount = unread.GetValueOrDefault(folder.Id),
                };
            }

            // Nest each folder under the closest folder above it that can be opened. Folders inside
            // a container that can't be opened (like Gmail's "[Gmail]") go to the top level.
            var roots = new List<FolderItem>();
            foreach (var item in byName.Values)
            {
                var parent = item.Folder.ParentFullName;
                while (parent is not null && !byName.ContainsKey(parent))
                {
                    var cut = parent.LastIndexOf(item.Folder.Delimiter!.Value);
                    parent = cut > 0 ? parent[..cut] : null;
                }

                if (parent is null) roots.Add(item);
                else byName[parent].Children.Add(item);
            }

            foreach (var item in SortFolders(roots))
            {
                if (accountItem is not null) accountItem.Children.Add(item);
                else items.Add(item);
            }

            foreach (var item in byName.Values)
            {
                var sorted = SortFolders(item.Children).ToList();
                item.Children.Clear();
                foreach (var child in sorted) item.Children.Add(child);
            }
        }

        if (allInboxes is not null)
        {
            allInboxes.UnreadCount = Flatten(items).OfType<FolderItem>()
                .Where(f => f.Role == FolderRole.Inbox && !f.IsVirtual)
                .Sum(f => f.UnreadCount);
        }

        try
        {
            await ApplyNavItemsAsync(items);
        }
        finally
        {
            UpdateInboxUnread();
        }
    }

    private Task ApplyNavItemsAsync(List<object> items)
    {

        // Same folders as before: just update the counts so the pane doesn't flicker.
        if (Flatten(items).Select(Key).SequenceEqual(Flatten(NavItems).Select(Key)))
        {
            foreach (var (fresh, shown) in Flatten(items).OfType<FolderItem>().Zip(Flatten(NavItems).OfType<FolderItem>()))
            {
                shown.UnreadCount = fresh.UnreadCount;
            }

            return Task.CompletedTask;
        }

        NavItems.Clear();
        foreach (var item in items)
        {
            NavItems.Add(item);
        }

        if (SelectedFolder is { } selected)
        {
            SelectedFolder = FolderItems().FirstOrDefault(f => f.Id == selected.Id);
        }

        NavItemsRebuilt?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    private static IEnumerable<FolderItem> SortFolders(IEnumerable<FolderItem> folders) => folders
        .OrderBy(f => FolderItem.RoleOrder(f.Role))
        .ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    /// <summary>Every item in the pane, folders inside folders included, in display order.</summary>
    private static IEnumerable<object> Flatten(IEnumerable<object> items)
    {
        foreach (var item in items)
        {
            yield return item;
            if (item is FolderItem f)
            {
                foreach (var child in Flatten(f.Children)) yield return child;
            }
            else if (item is AccountNavItem a)
            {
                foreach (var child in Flatten(a.Children)) yield return child;
            }
        }
    }

    private static string Key(object item) => item switch
    {
        FolderItem f => $"f{f.Id}:{f.Name}:{f.Folder.FullName}:{f.Children.Count}:{f.AccountColor}",
        AccountNavItem a => $"a{a.AccountId}:{a.AccountColor}:{a.Children.Count}",
        _ => "",
    };

    private async Task RefreshUnreadCountAsync(long folderId)
    {
        if (FolderItems().FirstOrDefault(f => f.Id == folderId) is { } folder)
        {
            folder.UnreadCount = await _mail.Store.GetUnreadCountAsync(folderId);
        }

        // "All inboxes" counts the unread mail of every inbox.
        if (FolderItems().FirstOrDefault(f => f.IsAllInboxes) is { } all)
        {
            all.UnreadCount = FolderItems().Where(f => f.Role == FolderRole.Inbox && !f.IsVirtual).Sum(f => f.UnreadCount);
        }

        UpdateInboxUnread();
    }

    private IEnumerable<FolderItem> FolderItems() => Flatten(NavItems).OfType<FolderItem>();

    /// <summary>Where <paramref name="folder"/> can be moved: null means the top level of its account.</summary>
    public IReadOnlyList<FolderItem?> MoveTargets(FolderItem folder)
    {
        var targets = new List<FolderItem?>();
        if (CanMoveFolder(folder, null)) targets.Add(null);
        targets.AddRange(FolderItems().Where(t => CanMoveFolder(folder, t)));
        return targets;
    }

    /// <summary>
    /// False for moves the server would refuse, such as into Trash, Sent or anything inside Gmail's
    /// "[Gmail]" (Starred, All Mail, Important and the rest).
    /// </summary>
    public bool CanMoveFolder(FolderItem folder, FolderItem? newParent) =>
        folder.Folder.CanMoveTo(newParent?.Folder, _accountFolders.GetValueOrDefault(folder.AccountId) ?? []);

    /// <summary>
    /// Moves a folder (and the folders inside it) into <paramref name="newParent"/>, or to the top
    /// level when that is null. The move is made on the mail server, so other mail apps see it too.
    /// </summary>
    public async Task MoveFolderAsync(FolderItem folder, FolderItem? newParent)
    {
        await _mail.MoveFolderAsync(folder.Id, newParent?.Id);
        await RefreshFromCacheAsync();
    }

    /// <summary>Folder menu > Mark all as read.</summary>
    public async Task MarkFolderReadAsync(FolderItem folder)
    {
        await _mail.MarkFolderReadAsync(folder.Id);
        await RefreshUnreadCountAsync(folder.Id);
        await MailList.RefreshAsync();
    }

    /// <summary>Folder menu > Empty folder (Trash and Junk). Returns how many messages were deleted.</summary>
    public async Task<int> EmptyFolderAsync(FolderItem folder)
    {
        var count = await _mail.EmptyFolderAsync(folder.Id);
        await RefreshUnreadCountAsync(folder.Id);
        await MailList.RefreshAsync();
        return count;
    }

    /// <summary>Makes a folder inside <paramref name="parent"/>, or at the top of the account.</summary>
    public async Task CreateFolderAsync(Guid accountId, FolderItem? parent, string name)
    {
        await _mail.CreateFolderAsync(accountId, parent?.Id, name);
        await RefreshFromCacheAsync();
    }

    public async Task RenameFolderAsync(FolderItem folder, string name)
    {
        await _mail.RenameFolderAsync(folder.Id, name);
        await RefreshFromCacheAsync();
    }

    public async Task DeleteFolderAsync(FolderItem folder)
    {
        var wasOpen = SelectedFolder?.Id == folder.Id;
        await _mail.DeleteFolderAsync(folder.Id);
        await RefreshFromCacheAsync();
        if (wasOpen) SelectedFolder = FirstInbox();
    }

    private FolderItem? FirstInbox() =>
        FolderItems().FirstOrDefault(f => f.Role == FolderRole.Inbox) ?? FolderItems().FirstOrDefault();

    private async Task WatchSnoozesAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            if (HasAccounts) await CheckSnoozesAsync();
        }
        while (await timer.WaitForNextTickAsync());
    }

    private async void StartAutoSync()
    {
        if (_autoSyncStarted) return;
        _autoSyncStarted = true;

        // Snoozed mail comes back on time, checked every half minute.
        _ = WatchSnoozesAsync();

        // Live Inbox connections (Settings > Notifications and background).
        UpdateWatchers();

        // Runs on the UI thread for the life of the app; each round is one sync of every account, every
        // SyncIntervalMinutes (Settings). Changing the setting starts the wait over.
        while (true)
        {
            var minutes = _settings.SyncIntervalMinutes;
            using var changed = new CancellationTokenSource();
            _intervalChanged = changed;
            try
            {
                await Task.Delay(minutes == 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromMinutes(minutes), changed.Token);
            }
            catch (OperationCanceledException)
            {
                continue;
            }

            if (HasAccounts && !IsSyncing)
            {
                await SyncAllAsync();
            }
        }
    }
}
