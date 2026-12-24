using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moth.Core;
using Moth.Core.Accounts;
using Moth.Core.Model;
using Moth.Core.Online;
using Moth.Core.Todo;
using Moth.Models;
using Moth.Services;

namespace Moth.ViewModels;

/// <summary>
/// The Tasks page: Microsoft To Do and Google Tasks lists of the accounts in Moth, an "On this PC" list, and
/// "Flagged email" (flagged messages as tasks; ticking one removes the flag). Everything shown comes from tasks.db
/// and mail.db; syncing refreshes it in the background, as often as set in Settings > Tasks. Changes show at once,
/// while Microsoft or Google is still being told, and are taken back if that fails.
/// </summary>
public sealed partial class TasksViewModel : ObservableObject
{
    private readonly TodoService _todo;
    private readonly MailService _mail;
    private readonly AppSettings _settings;
    private List<MailAccount> _accounts = [];
    private Dictionary<long, TodoList> _lists = [];
    private readonly InstantList<TodoItem> _tasks = new(t => t.Id, (t, id) => t with { Id = id });
    private readonly InstantList<MessageSummary> _flagged = new(m => m.Id, (m, id) => m with { Id = id });
    private readonly FailedSaves<FailedTask> _failed = new();
    private int _reload;
    private bool _drawing;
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
        if (_drawing) return; // drawing goes on with the tasks
        DrawTasks();
        if (value?.IsFlaggedEmail == true) _ = ReloadAsync(); // flags change on the Mail page too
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

    /// <summary>Whether the error is about something typed that can be opened again.</summary>
    public bool CanRetry => _failed.Any;

    /// <summary>What couldn't be saved, to open in the editor again.</summary>
    public FailedTask? TakeFailed()
    {
        if (!_failed.Any) return null;
        var failed = _failed.Take();
        ClearError();
        return failed;
    }

    /// <summary>The error bar was closed.</summary>
    public void DismissError()
    {
        _failed.Clear();
        ClearError();
    }

    /// <summary>Clears the message, unless there is still something typed to rescue.</summary>
    private void ClearError()
    {
        ErrorMessage = _failed.Any ? _failed.Message : null;
        OnPropertyChanged(nameof(CanRetry));
    }

    /// <summary>Done when every change has reached Microsoft or Google, or failed.</summary>
    public Task WhenSavedAsync() => Task.WhenAll(_tasks.WhenDoneAsync(), _flagged.WhenDoneAsync());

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
            ClearError();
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

    /// <summary>Adds a task to a list.</summary>
    public Task SaveNewAsync(long listId, TodoItem task) => RunAsync(AddAsync(listId, task), task.Title, new FailedTask(null, listId, task));

    private Task<TodoItem> AddAsync(long listId, TodoItem task) => _tasks.AddAsync(
        task.Cleaned() with { ListId = listId, UpdatedUtc = DateTimeOffset.UtcNow },
        () => _todo.CreateAsync(AccountOf(listId), listId, task), out _);

    /// <summary>Saves what was typed in the editor; moving a task to another list makes a copy there and deletes the original.</summary>
    public async Task SaveAsync(TodoItem original, long listId, TodoItem typed)
    {
        var failed = new FailedTask(original, listId, typed);
        if (listId == original.ListId)
        {
            await ChangeAsync(original, t => t with
            {
                Title = typed.Title, Notes = typed.Notes, Due = typed.Due, IsImportant = typed.IsImportant, IsCompleted = typed.IsCompleted,
            }, failed);
            return;
        }

        var add = AddAsync(listId, typed);
        var delete = _tasks.EditAsync(original, _ => null, async t =>
        {
            try
            {
                await add;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw new ItemNotCreatedException(); // said once, for the copy
            }
            await _todo.DeleteAsync(AccountOf(t.ListId), t);
            return null;
        });
        await Task.WhenAll(RunAsync(add, typed.Title, failed), RunAsync(delete, original.Title));
    }

    /// <summary>The tick box: a task is marked done or not done; a flagged message loses its flag.</summary>
    public async Task ToggleDoneAsync(TaskRowItem row)
    {
        if (row.Message is { } message)
        {
            await RunAsync(_flagged.EditAsync(message, _ => null, async m =>
            {
                await _mail.SetFlaggedAsync(m.Id, false);
                return null;
            }), row.Title);
            return;
        }
        if (row.Task is not { } task) return;
        var done = !task.IsCompleted;
        await ChangeAsync(task, t => t with { IsCompleted = done });
    }

    public async Task ToggleStarAsync(TaskRowItem row)
    {
        if (row.Task is not { } task) return;
        var star = !task.IsImportant;
        await ChangeAsync(task, t => t with { IsImportant = star });
    }

    public Task DeleteAsync(TodoItem task) => RunAsync(_tasks.EditAsync(task, _ => null, async t =>
    {
        await _todo.DeleteAsync(AccountOf(t.ListId), t);
        return null;
    }), task.Title);

    private Task ChangeAsync(TodoItem task, Func<TodoItem, TodoItem> change, FailedTask? typed = null)
    {
        // The times too, as the service will set them, so the task doesn't move in the list once it is saved.
        var now = DateTimeOffset.UtcNow;
        TodoItem Changed(TodoItem t)
        {
            var changed = change(t).Cleaned();
            return changed with { UpdatedUtc = now, CompletedUtc = changed.IsCompleted ? t.CompletedUtc ?? now : null };
        }
        return RunAsync(_tasks.EditAsync(task, Changed, async t => await _todo.UpdateAsync(AccountOf(t.ListId), t, Changed(t))), task.Title, typed);
    }

    /// <summary>The account a list belongs to, or null for On this PC.</summary>
    private MailAccount? AccountOf(long listId)
    {
        var list = _lists.TryGetValue(listId, out var l) ? l : throw new InvalidOperationException("That list isn't there any more.");
        return list.IsLocal ? null : _accounts.FirstOrDefault(a => a.Id == list.AccountId);
    }

    /// <summary>Shows a change that was just started, waits for it, and says what went wrong, if anything.</summary>
    private async Task RunAsync(Task change, string title, FailedTask? typed = null)
    {
        ClearError();
        Draw();
        try
        {
            await change;
        }
        catch (ItemNotCreatedException)
        {
            // The task itself couldn't be added, which has been said.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CrashReporter.Report(ex, "Changing a task");
            if (typed is null)
            {
                ErrorMessage = $"Couldn't save the change to \"{title}\": {ex.Message}";
            }
            else
            {
                _failed.Add(typed, title, ex.Message);
                ClearError();
            }
        }
        await ReloadAsync();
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

    /// <summary>Re-reads lists, tasks and flagged messages, and shows them.</summary>
    public async Task ReloadAsync()
    {
        var reload = ++_reload;
        try
        {
            while (true)
            {
                var (tasksBegun, flaggedBegun) = (_tasks.BeginLoad(), _flagged.BeginLoad());
                var accounts = (await _mail.GetAccountsAsync()).ToList();
                var lists = await _todo.Store.GetListsAsync();
                var tasks = await _todo.Store.GetTasksAsync();
                var flagged = _settings.FlaggedMailAsTasks ? await _mail.Store.GetFlaggedAsync() : [];
                if (reload != _reload) return; // a newer one is on its way
                if (!_tasks.Load(tasksBegun, tasks) | !_flagged.Load(flaggedBegun, flagged)) continue; // a change was saved meanwhile
                _accounts = accounts;
                _lists = lists.ToDictionary(l => l.Id);
                break;
            }
            Draw();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            CrashReporter.Report(ex, "Loading tasks");
        }
    }

    /// <summary>Shows the lists (with open counts), problems and the selected list's tasks, with changes under way applied.</summary>
    private void Draw()
    {
        var byId = _accounts.ToDictionary(a => a.Id);
        var lists = _lists.Values.Where(l => l.IsLocal || (_settings.TasksSyncOnline && byId.ContainsKey(l.AccountId))).ToList();
        var open = _tasks.Items.Where(t => !t.IsCompleted).GroupBy(t => t.ListId).ToDictionary(g => g.Key, g => g.Count());

        var keep = SelectedList?.Id ?? _settings.LastTaskList;
        var items = new List<TaskListItem>();
        if (_settings.FlaggedMailAsTasks) items.Add(new TaskListItem(TaskListItem.FlaggedEmailId, "Flagged email", null, _flagged.Items.Count));
        items.AddRange(lists
            .OrderBy(l => l.IsLocal ? 1 : 0)
            .ThenBy(l => l.IsLocal ? "" : byId[l.AccountId].EmailAddress, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(l => l.IsDefault)
            .ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(l => new TaskListItem(l.Id, l.Name, l.IsLocal ? null : byId[l.AccountId].EmailAddress, open.GetValueOrDefault(l.Id),
                l.IsLocal || _todo.SyncsStars(byId[l.AccountId]))));

        _drawing = true;
        try
        {
            ListUpdate.Apply(Lists, items, (a, b) => a.IsSameList(b), (row, newer) => row.OpenCount = newer.OpenCount);
            OnPropertyChanged(nameof(EditableLists));
            SelectedList = Lists.FirstOrDefault(l => l.Id == keep)
                ?? Lists.FirstOrDefault(l => !l.IsFlaggedEmail && l.HasAccountLabel && _lists[l.Id].IsDefault)
                ?? Lists.FirstOrDefault(l => !l.IsFlaggedEmail)
                ?? Lists.FirstOrDefault();
        }
        finally
        {
            _drawing = false;
        }

        var problems = !_settings.TasksSyncOnline ? [] : _accounts.Where(_todo.Supports)
            .Select(a => new FeatureAccountItem(a, _todo.GetStatus(a), OnlineFeature.Tasks)).Where(p => p.HasProblem).ToList();
        ListUpdate.Apply(Problems, problems, (a, b) => a.Account == b.Account && a.Status == b.Status);
        DrawTasks();
    }

    private void DrawTasks()
    {
        List<TaskRowItem> open = [], done = [];
        if (SelectedList is { IsFlaggedEmail: true })
        {
            open.AddRange(_flagged.Items.Select(m => new TaskRowItem(m)));
        }
        else if (SelectedList is { } list)
        {
            var tasks = _tasks.Items.Where(t => t.ListId == list.Id).ToList();
            open.AddRange(TodoSorting.Sort(tasks.Where(t => !t.IsCompleted), _settings.TaskSort).Select(t => new TaskRowItem(t, null)));
            if (_settings.ShowCompletedTasks)
                done.AddRange(tasks.Where(t => t.IsCompleted).OrderByDescending(t => t.CompletedUtc ?? t.UpdatedUtc).Select(t => new TaskRowItem(t, null)));
        }

        ListUpdate.Apply(Open, open, Same, (row, newer) => row.Update(newer));
        ListUpdate.Apply(Done, done, Same, (row, newer) => row.Update(newer));
        HasDone = Done.Count > 0;
        DoneHeader = $"Completed ({Done.Count})";
        IsListEmpty = Open.Count == 0;

        bool Same(TaskRowItem a, TaskRowItem b) => a.IsMail == b.IsMail && IdOf(a) == IdOf(b) && a.LooksLike(b);
        long? IdOf(TaskRowItem row) => row.Message?.Id ?? (row.Task is { } t ? _tasks.CurrentId(t.Id) : null);
    }
}
