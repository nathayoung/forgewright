using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinUIMail.Core;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Online;
using WinUIMail.Core.Todo;
using WinUIMail.Models;
using WinUIMail.Services;

namespace WinUIMail.ViewModels;

/// <summary>
/// The Tasks page: Microsoft To Do and Google Tasks lists of the accounts in Moth, an "On this PC" list, and
/// "Flagged email" (flagged messages as tasks; ticking one removes the flag). Everything shown comes from tasks.db
/// and mail.db; syncing refreshes it in the background, as often as set in Settings > Tasks.
/// </summary>
public sealed partial class TasksViewModel : ObservableObject
{
    private readonly TodoService _todo;
    private readonly MailService _mail;
    private readonly AppSettings _settings;
    private List<MailAccount> _accounts = [];
    private Dictionary<long, TodoList> _lists = [];
    private bool _started;

    public TasksViewModel(TodoService todo, MailService mail, AppSettings settings)
    {
        _todo = todo;
        _mail = mail;
        _settings = settings;
        IsEnabled = settings.TasksEnabled;
        settings.TasksSettingsChanged += async (_, _) =>
        {
            IsEnabled = settings.TasksEnabled;
            if (_started) await ReloadAsync();
        };
    }

    [ObservableProperty]
    public partial bool IsEnabled { get; set; }

    /// <summary>The list pane.</summary>
    public ObservableCollection<TaskListItem> Lists { get; } = [];

    /// <summary>Open tasks of the selected list.</summary>
    public ObservableCollection<TaskRowItem> Open { get; } = [];

    /// <summary>Finished tasks of the selected list (shown when turned on in Settings).</summary>
    public ObservableCollection<TaskRowItem> Done { get; } = [];

    public ObservableCollection<FeatureAccountItem> Problems { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedTitle), nameof(CanAdd), nameof(IsFlaggedEmail))]
    public partial TaskListItem? SelectedList { get; set; }

    partial void OnSelectedListChanged(TaskListItem? value)
    {
        if (value is not null) _settings.LastTaskList = value.Id;
        _ = ReloadTasksAsync();
    }

    public string SelectedTitle => SelectedList?.Name ?? "Tasks";

    /// <summary>New tasks can be typed in every list but Flagged email.</summary>
    public bool CanAdd => SelectedList is { IsFlaggedEmail: false };

    public bool IsFlaggedEmail => SelectedList?.IsFlaggedEmail == true;

    [ObservableProperty]
    public partial bool HasDone { get; set; }

    [ObservableProperty]
    public partial bool IsListEmpty { get; set; }

    [ObservableProperty]
    public partial string DoneHeader { get; set; } = "Completed";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SyncCommand))]
    public partial bool IsSyncing { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = "Not updated yet";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public async Task LoadAsync()
    {
        await ReloadAsync();
        if (_started) return;
        _started = true;
        _ = SyncAsync();
        _ = AutoSyncLoopAsync();
    }

    [RelayCommand(CanExecute = nameof(CanSync))]
    private async Task SyncAsync()
    {
        if (IsSyncing) return;
        IsSyncing = true;
        StatusText = "Updating tasks…";
        try
        {
            _accounts = (await _mail.GetAccountsAsync()).ToList();
            if (_settings.TasksSyncOnline) await _todo.SyncAllAsync(_accounts);
            StatusText = $"Updated {DateTime.Now:t}";
            ErrorMessage = null;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            CrashReporter.Report(ex, "Tasks sync");
            StatusText = "Couldn't update";
        }
        finally
        {
            IsSyncing = false;
        }
        await ReloadAsync();
    }

    private bool CanSync() => !IsSyncing;

    public async Task ConnectAsync(FeatureAccountItem item)
    {
        IsSyncing = true;
        try
        {
            var status = await _todo.ConnectAsync(item.Account);
            ErrorMessage = status.Outcome is FeatureSyncOutcome.Synced or FeatureSyncOutcome.NeedsAccess ? null : status.Message;
        }
        catch (OperationCanceledException)
        {
            // The user closed the permission screen; the bar stays so they can try again.
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsSyncing = false;
        }
        await ReloadAsync();
    }

    /// <summary>Lists new tasks can go in (for the editor's List box): every stored list but Flagged email.</summary>
    public IReadOnlyList<TaskListItem> EditableLists => Lists.Where(l => !l.IsFlaggedEmail).ToList();

    /// <summary>Adds a task with just a title (the box at the top of the list).</summary>
    public Task AddQuickAsync(string title) =>
        string.IsNullOrWhiteSpace(title) || SelectedList is not { IsFlaggedEmail: false } list
            ? Task.CompletedTask
            : SaveNewAsync(list.Id, new TodoItem { Title = title });

    /// <summary>Adds a task to a list. Returns a problem to show, or null.</summary>
    public Task<string?> SaveNewAsync(long listId, TodoItem task) => ChangeAsync(listId,
        account => _todo.CreateAsync(account, listId, task));

    /// <summary>Saves changes to a task; moving it to another list makes a copy there and deletes the original.</summary>
    public async Task<string?> SaveAsync(TaskRowItem row, long listId, TodoItem changed)
    {
        if (row.Task is not { } original) return null;
        if (listId == original.ListId) return await ChangeAsync(listId, account => _todo.UpdateAsync(account, original, changed));

        var problem = await SaveNewAsync(listId, changed);
        return problem ?? await ChangeAsync(original.ListId, async account =>
        {
            await _todo.DeleteAsync(account, original);
            return original;
        });
    }

    /// <summary>The tick box: a task is marked done or not done; a flagged message loses (or gets back) its flag.</summary>
    public async Task ToggleDoneAsync(TaskRowItem row)
    {
        if (row.Message is { } message)
        {
            try
            {
                await _mail.SetFlaggedAsync(message.Id, false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ErrorMessage = $"Couldn't remove the flag: {ex.Message}";
            }
            await ReloadAsync();
            return;
        }
        if (row.Task is { } task) await ChangeAsync(task.ListId, account => _todo.SetCompletedAsync(account, task, !task.IsCompleted));
    }

    public async Task ToggleStarAsync(TaskRowItem row)
    {
        if (row.Task is { } task)
            await ChangeAsync(task.ListId, account => _todo.UpdateAsync(account, task, task with { IsImportant = !task.IsImportant }));
    }

    public async Task DeleteAsync(TaskRowItem row)
    {
        if (row.Task is { } task)
            await ChangeAsync(task.ListId, async account =>
            {
                await _todo.DeleteAsync(account, task);
                return task;
            });
    }

    /// <summary>Runs a change against a list's account, shows any problem, then reloads.</summary>
    private async Task<string?> ChangeAsync(long listId, Func<MailAccount?, Task<TodoItem>> change)
    {
        string? problem = null;
        try
        {
            var list = _lists.TryGetValue(listId, out var l) ? l : throw new InvalidOperationException("That list isn't there any more.");
            var account = list.IsLocal ? null : _accounts.FirstOrDefault(a => a.Id == list.AccountId);
            await change(account);
            ErrorMessage = null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CrashReporter.Report(ex, "Changing a task");
            problem = ex.Message;
            ErrorMessage = $"Couldn't save the change: {ex.Message}";
        }
        await ReloadAsync();
        return problem;
    }

    private async Task AutoSyncLoopAsync()
    {
        CancellationTokenSource? changed = null;
        _settings.TasksSettingsChanged += (_, _) => changed?.Cancel();
        while (true)
        {
            var minutes = _settings.TaskSyncMinutes;
            using var wait = new CancellationTokenSource();
            changed = wait;
            try
            {
                await Task.Delay(minutes == 0 || !_settings.TasksSyncOnline ? Timeout.InfiniteTimeSpan : TimeSpan.FromMinutes(minutes), wait.Token);
            }
            catch (OperationCanceledException)
            {
                continue;
            }
            await SyncAsync();
        }
    }

    /// <summary>Re-reads lists (with open counts) and the selected list's tasks.</summary>
    public async Task ReloadAsync()
    {
        try
        {
            _accounts = (await _mail.GetAccountsAsync()).ToList();
            var byId = _accounts.ToDictionary(a => a.Id);
            var lists = (await _todo.Store.GetListsAsync())
                .Where(l => l.IsLocal || (_settings.TasksSyncOnline && byId.ContainsKey(l.AccountId)))
                .ToList();
            _lists = lists.ToDictionary(l => l.Id);
            var open = (await _todo.Store.GetTasksAsync()).Where(t => !t.IsCompleted).GroupBy(t => t.ListId).ToDictionary(g => g.Key, g => g.Count());

            var keep = SelectedList?.Id ?? _settings.LastTaskList;
            var items = new List<TaskListItem>();
            if (_settings.FlaggedMailAsTasks)
                items.Add(new TaskListItem(TaskListItem.FlaggedEmailId, "Flagged email", null, (await _mail.Store.GetFlaggedAsync()).Count));
            items.AddRange(lists
                .OrderBy(l => l.IsLocal ? 1 : 0)
                .ThenBy(l => l.IsLocal ? "" : byId[l.AccountId].EmailAddress, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(l => l.IsDefault)
                .ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(l => new TaskListItem(l.Id, l.Name, l.IsLocal ? null : byId[l.AccountId].EmailAddress, open.GetValueOrDefault(l.Id),
                    l.IsLocal || _todo.SyncsStars(byId[l.AccountId]))));

            Lists.Clear();
            foreach (var i in items) Lists.Add(i);
            OnPropertyChanged(nameof(EditableLists));

            Problems.Clear();
            if (_settings.TasksSyncOnline)
            {
                foreach (var account in _accounts.Where(_todo.Supports))
                {
                    var item = new FeatureAccountItem(account, _todo.GetStatus(account), OnlineFeature.Tasks);
                    if (item.HasProblem) Problems.Add(item);
                }
            }

            var select = Lists.FirstOrDefault(l => l.Id == keep)
                ?? Lists.FirstOrDefault(l => !l.IsFlaggedEmail && l.HasAccountLabel && _lists[l.Id].IsDefault)
                ?? Lists.FirstOrDefault(l => !l.IsFlaggedEmail)
                ?? Lists.FirstOrDefault();
            if (ReferenceEquals(select, SelectedList)) await ReloadTasksAsync();
            else SelectedList = select; // reloads the tasks
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            CrashReporter.Report(ex, "Loading tasks");
        }
    }

    private async Task ReloadTasksAsync()
    {
        // Read first, then replace the rows in one go: two reloads can overlap, and each must leave one set of rows.
        var list = SelectedList;
        if (list is null)
        {
            Open.Clear();
            Done.Clear();
            IsListEmpty = true;
            HasDone = false;
            return;
        }

        if (list.IsFlaggedEmail)
        {
            var flagged = await _mail.Store.GetFlaggedAsync();
            if (!ReferenceEquals(list, SelectedList)) return;
            Open.Clear();
            Done.Clear();
            foreach (var m in flagged) Open.Add(new TaskRowItem(m));
        }
        else
        {
            var tasks = await _todo.Store.GetTasksAsync(list.Id);
            if (!ReferenceEquals(list, SelectedList)) return;
            Open.Clear();
            Done.Clear();
            foreach (var t in TodoSorting.Sort(tasks.Where(t => !t.IsCompleted), _settings.TaskSort)) Open.Add(new TaskRowItem(t, null));
            if (_settings.ShowCompletedTasks)
                foreach (var t in tasks.Where(t => t.IsCompleted).OrderByDescending(t => t.CompletedUtc ?? t.UpdatedUtc)) Done.Add(new TaskRowItem(t, null));
        }

        HasDone = Done.Count > 0;
        DoneHeader = $"Completed ({Done.Count})";
        IsListEmpty = Open.Count == 0;
    }
}
