using System.Net;
using Microsoft.Extensions.Time.Testing;
using Moth.Core.Accounts;
using Moth.Core.Online;
using Moth.Core.Security;
using Moth.Core.Tests.Calendar;
using Moth.Core.Tests.Online;
using Moth.Core.Todo;

namespace Moth.Core.Tests.Todo;

public sealed class TempTodoStore : IAsyncDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("moth-todo-tests-").FullName;
    public TodoStore Store { get; }

    private TempTodoStore() => Store = new TodoStore(Path.Combine(_dir, "tasks.db"));

    public static async Task<TempTodoStore> CreateAsync()
    {
        var t = new TempTodoStore();
        await t.Store.InitializeAsync();
        return t;
    }

    public ValueTask DisposeAsync()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }
}

public sealed class FakeTodoApi(AuthMethod method, bool stars) : ITodoApi
{
    public AuthMethod Method => method;
    public bool SupportsImportance => stars;
    public List<TodoList> Lists { get; } = [];
    public Dictionary<string, List<TodoItem>> Tasks { get; } = [];
    public List<string> Calls { get; } = [];

    public Task<IReadOnlyList<TodoList>> GetListsAsync(string accessToken, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<TodoList>>(Lists.ToList());

    /// <summary>Runs after the tasks were read and before the caller gets them, as when something changes during a download.</summary>
    public Func<Task>? DuringDownload { get; set; }

    public async Task<IReadOnlyList<TodoItem>> GetTasksAsync(string accessToken, string listRemoteId, CancellationToken ct = default)
    {
        var tasks = Tasks.TryGetValue(listRemoteId, out var l) ? l.ToList() : [];
        Calls.Add($"get {listRemoteId}");
        if (DuringDownload is { } during) await during();
        return tasks;
    }

    public Task<TodoItem> CreateAsync(string accessToken, string listRemoteId, TodoItem task, CancellationToken ct = default)
    {
        Calls.Add($"create {listRemoteId} {task.Title}");
        return Task.FromResult(task with { RemoteId = "t" + Calls.Count, IsImportant = stars && task.IsImportant });
    }

    public Task<TodoItem> UpdateAsync(string accessToken, string listRemoteId, TodoItem task, CancellationToken ct = default)
    {
        Calls.Add($"update {task.RemoteId} done={task.IsCompleted}");
        return Task.FromResult(task);
    }

    public Task DeleteAsync(string accessToken, string listRemoteId, string taskRemoteId, CancellationToken ct = default)
    {
        Calls.Add($"delete {taskRemoteId}");
        return Task.CompletedTask;
    }
}

public class TodoServiceTests
{
    private static readonly MailAccount Outlook = TestAccounts.Create("me@outlook.com") with { Auth = AuthMethod.Microsoft };
    private static readonly MailAccount Gmail = TestAccounts.Create("me@gmail.com") with { Auth = AuthMethod.Google };

    private sealed class Rig : IAsyncDisposable
    {
        public required TempTodoStore Temp { get; init; }
        public FakeFeatureAccess MsAccess { get; } = new(AuthMethod.Microsoft);
        public FakeFeatureAccess GoogleAccess { get; } = new(AuthMethod.Google);
        public FakeTodoApi MsApi { get; } = new(AuthMethod.Microsoft, stars: true);
        public FakeTodoApi GoogleApi { get; } = new(AuthMethod.Google, stars: false);
        public InMemoryCredentialStore Credentials { get; } = new();
        public FakeTimeProvider Clock { get; } = new(DateTimeOffset.Parse("2026-12-20T10:00Z"));
        public TodoService Service => field ??= new TodoService(Temp.Store, Credentials, [MsAccess, GoogleAccess], [MsApi, GoogleApi], Clock);

        public static async Task<Rig> CreateAsync() => new() { Temp = await TempTodoStore.CreateAsync() };
        public ValueTask DisposeAsync() => Temp.DisposeAsync();
    }

    [Fact]
    public async Task On_this_PC_list_always_exists_and_never_goes_online()
    {
        await using var rig = await Rig.CreateAsync();
        var local = Assert.Single(await rig.Temp.Store.GetListsAsync());
        Assert.True(local.IsLocal);

        var made = await rig.Service.CreateAsync(null, local.Id, new TodoItem { Title = "  Buy milk ", Due = new DateOnly(2026, 12, 21) });
        Assert.Equal("Buy milk", made.Title);
        var done = await rig.Service.SetCompletedAsync(null, made, true);
        Assert.Equal(rig.Clock.GetUtcNow(), done.CompletedUtc);
        var reopened = await rig.Service.SetCompletedAsync(null, done, false);
        Assert.Null(reopened.CompletedUtc);
        await rig.Service.DeleteAsync(null, reopened);
        Assert.Empty(await rig.Temp.Store.GetTasksAsync());
        Assert.Empty(rig.MsApi.Calls);
    }

    [Fact]
    public async Task Sync_downloads_lists_and_tasks_and_keeps_local_stars_for_Google()
    {
        await using var rig = await Rig.CreateAsync();
        rig.GoogleApi.Lists.Add(new TodoList { RemoteId = "g1", Name = "My Tasks", IsDefault = true });
        rig.GoogleApi.Tasks["g1"] = [new TodoItem { RemoteId = "a", Title = "Call mom" }];
        rig.MsApi.Lists.Add(new TodoList { RemoteId = "m1", Name = "Tasks", IsDefault = true });
        rig.MsApi.Tasks["m1"] = [new TodoItem { RemoteId = "b", Title = "Report", IsImportant = true }];

        var results = await rig.Service.SyncAllAsync([Outlook, Gmail]);
        Assert.All(results, r => Assert.Equal(FeatureSyncOutcome.Synced, r.Outcome));

        var googleTask = (await rig.Temp.Store.GetTasksAsync()).Single(t => t.RemoteId == "a");
        await rig.Temp.Store.SaveTaskAsync(googleTask with { IsImportant = true }); // starred on this PC
        await rig.Service.SyncAllAsync([Outlook, Gmail]);

        var all = await rig.Temp.Store.GetTasksAsync();
        Assert.True(all.Single(t => t.RemoteId == "a").IsImportant);
        Assert.True(all.Single(t => t.RemoteId == "b").IsImportant);
        Assert.Equal(3, (await rig.Temp.Store.GetListsAsync()).Count);
    }

    [Fact]
    public async Task Changes_go_to_the_provider_and_removed_accounts_are_forgotten()
    {
        await using var rig = await Rig.CreateAsync();
        rig.MsApi.Lists.Add(new TodoList { RemoteId = "m1", Name = "Tasks" });
        await rig.Service.SyncAllAsync([Outlook]);
        var list = (await rig.Temp.Store.GetListsAsync()).Single(l => l.RemoteId == "m1");

        var made = await rig.Service.CreateAsync(Outlook, list.Id, new TodoItem { Title = "Pay bill" });
        await rig.Service.SetCompletedAsync(Outlook, made, true);
        await rig.Service.DeleteAsync(Outlook, made);
        Assert.Equal(["get m1", "create m1 Pay bill", "update t2 done=True", "delete t2"], rig.MsApi.Calls);

        await rig.Service.SyncAllAsync([]);
        Assert.Single(await rig.Temp.Store.GetListsAsync()); // only On this PC
    }

    [Fact]
    public async Task A_sync_does_not_undo_a_change_made_while_it_was_downloading()
    {
        await using var rig = await Rig.CreateAsync();
        rig.MsApi.Lists.Add(new TodoList { RemoteId = "m1", Name = "Tasks" });
        rig.MsApi.Tasks["m1"] = [new TodoItem { RemoteId = "a", Title = "Report" }];
        await rig.Service.SyncAllAsync([Outlook]);
        var task = Assert.Single(await rig.Temp.Store.GetTasksAsync());

        // Ticked between the download and storing it. The server has the change, so the second download does too.
        rig.MsApi.Calls.Clear();
        rig.MsApi.DuringDownload = async () =>
        {
            rig.MsApi.DuringDownload = null;
            rig.MsApi.Tasks["m1"] = [(await rig.Service.SetCompletedAsync(Outlook, task, true)) with { Id = 0 }];
        };
        await rig.Service.SyncAllAsync([Outlook]);
        Assert.Equal(["get m1", "update a done=True", "get m1"], rig.MsApi.Calls);
        Assert.True(Assert.Single(await rig.Temp.Store.GetTasksAsync()).IsCompleted);

        // Something changed during every download: what is stored stays, rather than going back.
        rig.MsApi.Tasks["m1"] = [new TodoItem { RemoteId = "a", Title = "Old" }];
        rig.MsApi.DuringDownload = () => rig.Service.UpdateAsync(Outlook, task, task with { Title = "New" });
        Assert.Equal(FeatureSyncOutcome.Synced, (await rig.Service.SyncAccountAsync(Outlook)).Outcome);
        Assert.Equal("New", Assert.Single(await rig.Temp.Store.GetTasksAsync()).Title);
    }

    [Fact]
    public async Task Missing_permission_is_reported_and_connect_fixes_it()
    {
        await using var rig = await Rig.CreateAsync();
        rig.GoogleAccess.Throw = new FeatureAccessRequiredException(OnlineFeature.Tasks, "allow");
        Assert.Equal(FeatureSyncOutcome.NeedsAccess, (await rig.Service.SyncAccountAsync(Gmail)).Outcome);
        Assert.Equal(FeatureSyncOutcome.Synced, (await rig.Service.ConnectAsync(Gmail)).Outcome);
        Assert.Equal([OnlineFeature.Tasks], rig.GoogleAccess.Grants);
    }
}

public class TodoApiTests
{
    [Fact]
    public async Task Graph_reads_To_Do_tasks()
    {
        var api = new FakeWebApi(uri => uri.AbsolutePath.EndsWith("/tasks")
            ? (HttpStatusCode.OK, new
            {
                value = new object[]
                {
                    new
                    {
                        id = "t1", title = "Report", status = "completed", importance = "high",
                        body = new { content = "notes", contentType = "text" },
                        dueDateTime = new { dateTime = "2026-12-24T00:00:00.0000000", timeZone = "UTC" },
                        completedDateTime = new { dateTime = "2026-12-20T09:00:00.0000000", timeZone = "UTC" },
                        lastModifiedDateTime = "2026-12-20T09:00:00Z",
                    },
                },
            })
            : (HttpStatusCode.OK, new { value = new[] { new { id = "l1", displayName = "Tasks", wellknownListName = "defaultList" } } }));
        var graph = new GraphTodoApi(new HttpClient(api));
        var list = Assert.Single(await graph.GetListsAsync("t"));
        Assert.True(list.IsDefault);
        var task = Assert.Single(await graph.GetTasksAsync("t", "l1"));
        Assert.Equal(new DateOnly(2026, 12, 24), task.Due);
        Assert.True(task.IsCompleted && task.IsImportant);
        Assert.Equal("notes", task.Notes);
    }

    [Fact]
    public async Task Google_writes_due_as_midnight_UTC_and_skips_deleted_tasks()
    {
        var api = FakeWebApi.ByRequest(r => r.Method == HttpMethod.Get
            ? (HttpStatusCode.OK, new
            {
                items = new object[]
                {
                    new { id = "a", title = "Keep", status = "needsAction", due = "2026-12-24T00:00:00.000Z", updated = "2026-12-20T09:00:00.000Z" },
                    new { id = "b", title = "Gone", status = "needsAction", deleted = true },
                },
            })
            : (HttpStatusCode.OK, new { id = "c", title = "New", status = "needsAction", due = "2026-12-25T00:00:00.000Z" }));
        var google = new GoogleTodoApi(new HttpClient(api));

        var tasks = await google.GetTasksAsync("t", "l1");
        Assert.Equal(["Keep"], tasks.Select(t => t.Title));
        Assert.Equal(new DateOnly(2026, 12, 24), tasks[0].Due);

        var made = await google.CreateAsync("t", "l1", new TodoItem { Title = "New", Due = new DateOnly(2026, 12, 25), IsImportant = true });
        Assert.True(made.IsImportant); // kept on this PC
        Assert.Equal("2026-12-25T00:00:00.000Z", api.Bodies[^1].GetProperty("due").GetString());
    }

    [Fact]
    public void Sorting_puts_due_soonest_or_starred_first()
    {
        var a = new TodoItem { Title = "b", Due = new DateOnly(2026, 12, 30) };
        var b = new TodoItem { Title = "a", IsImportant = true };
        var c = new TodoItem { Title = "c", Due = new DateOnly(2026, 12, 21) };
        Assert.Equal(["c", "b", "a"], TodoSorting.Sort([a, b, c], TodoSort.DueDate).Select(t => t.Title));
        Assert.Equal(["a", "c", "b"], TodoSorting.Sort([a, b, c], TodoSort.Importance).Select(t => t.Title));
        Assert.Equal(["a", "b", "c"], TodoSorting.Sort([a, b, c], TodoSort.Title).Select(t => t.Title));
        Assert.True(c.IsOverdue(new DateOnly(2026, 12, 22)));
    }
}
