using System.Globalization;
using System.Text.Json;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Online;

namespace WinUIMail.Core.Todo;

/// <summary>A provider's to-do web API (Microsoft To Do through Graph, or Google Tasks).</summary>
public interface ITodoApi
{
    AuthMethod Method { get; }

    /// <summary>False for Google Tasks, which has no star: stars then stay on this PC.</summary>
    bool SupportsImportance { get; }

    Task<IReadOnlyList<TodoList>> GetListsAsync(string accessToken, CancellationToken ct = default);

    /// <summary>Every task of a list, finished ones included.</summary>
    Task<IReadOnlyList<TodoItem>> GetTasksAsync(string accessToken, string listRemoteId, CancellationToken ct = default);

    Task<TodoItem> CreateAsync(string accessToken, string listRemoteId, TodoItem task, CancellationToken ct = default);

    Task<TodoItem> UpdateAsync(string accessToken, string listRemoteId, TodoItem task, CancellationToken ct = default);

    Task DeleteAsync(string accessToken, string listRemoteId, string taskRemoteId, CancellationToken ct = default);
}

/// <summary>Microsoft To Do, through Microsoft Graph.</summary>
public sealed class GraphTodoApi(HttpClient? http = null) : WebApiBase(http), ITodoApi
{
    public const string BaseUrl = "https://graph.microsoft.com/v1.0/me/todo/lists";

    public AuthMethod Method => AuthMethod.Microsoft;
    public bool SupportsImportance => true;
    protected override string ProviderName => "Microsoft";
    protected override OnlineFeature Feature => OnlineFeature.Tasks;

    public async Task<IReadOnlyList<TodoList>> GetListsAsync(string accessToken, CancellationToken ct = default)
    {
        var list = new List<TodoList>();
        string? url = BaseUrl;
        while (url is not null)
        {
            var page = await GetJsonAsync(url, accessToken, ct).ConfigureAwait(false);
            foreach (var l in Items(page, "value"))
            {
                list.Add(new TodoList
                {
                    RemoteId = Str(l, "id"),
                    Name = NullIfBlank(Str(l, "displayName")) ?? "Tasks",
                    IsDefault = Str(l, "wellknownListName") == "defaultList",
                });
            }
            url = Str(page, "@odata.nextLink");
        }
        return list;
    }

    public async Task<IReadOnlyList<TodoItem>> GetTasksAsync(string accessToken, string listRemoteId, CancellationToken ct = default)
    {
        var list = new List<TodoItem>();
        string? url = $"{BaseUrl}/{Uri.EscapeDataString(listRemoteId)}/tasks?$top=100";
        while (url is not null)
        {
            var page = await GetJsonAsync(url, accessToken, ct).ConfigureAwait(false);
            foreach (var t in Items(page, "value")) list.Add(Read(t));
            url = Str(page, "@odata.nextLink");
        }
        return list;
    }

    public async Task<TodoItem> CreateAsync(string accessToken, string listRemoteId, TodoItem task, CancellationToken ct = default) =>
        Read(await SendJsonAsync(HttpMethod.Post, $"{BaseUrl}/{Uri.EscapeDataString(listRemoteId)}/tasks", accessToken, Body(task), ct)
            .ConfigureAwait(false));

    public async Task<TodoItem> UpdateAsync(string accessToken, string listRemoteId, TodoItem task, CancellationToken ct = default) =>
        Read(await SendJsonAsync(HttpMethod.Patch,
            $"{BaseUrl}/{Uri.EscapeDataString(listRemoteId)}/tasks/{Uri.EscapeDataString(task.RemoteId!)}", accessToken, Body(task), ct)
            .ConfigureAwait(false));

    public Task DeleteAsync(string accessToken, string listRemoteId, string taskRemoteId, CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Delete,
            $"{BaseUrl}/{Uri.EscapeDataString(listRemoteId)}/tasks/{Uri.EscapeDataString(taskRemoteId)}", accessToken, null, ct);

    internal static TodoItem Read(JsonElement t)
    {
        var due = Str(Obj(t, "dueDateTime"), "dateTime");
        var completed = Str(Obj(t, "completedDateTime"), "dateTime");
        var changed = Str(t, "lastModifiedDateTime") ?? Str(t, "createdDateTime");
        return new TodoItem
        {
            RemoteId = Str(t, "id"),
            ETag = Str(t, "@odata.etag"),
            Title = Str(t, "title") ?? "",
            Notes = NullIfBlank(Str(Obj(t, "body"), "content")),
            Due = DateTime.TryParse(due, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? DateOnly.FromDateTime(d) : null,
            IsCompleted = Str(t, "status") == "completed",
            CompletedUtc = DateTime.TryParse(completed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var c)
                ? new DateTimeOffset(c, TimeSpan.Zero) : null,
            IsImportant = Str(t, "importance") == "high",
            UpdatedUtc = DateTimeOffset.TryParse(changed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var u) ? u : DateTimeOffset.UtcNow,
        };
    }

    internal static Dictionary<string, object?> Body(TodoItem t) => new()
    {
        ["title"] = t.Title,
        ["body"] = new { content = t.Notes ?? "", contentType = "text" },
        // To Do keeps a due day as midnight in a time zone; UTC keeps the day the same everywhere.
        ["dueDateTime"] = t.Due is { } d
            ? new { dateTime = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T00:00:00", timeZone = "UTC" }
            : null,
        ["status"] = t.IsCompleted ? "completed" : "notStarted",
        ["importance"] = t.IsImportant ? "high" : "normal",
    };
}

/// <summary>Google Tasks.</summary>
public sealed class GoogleTodoApi(HttpClient? http = null) : WebApiBase(http), ITodoApi
{
    public const string BaseUrl = "https://tasks.googleapis.com/tasks/v1";

    public AuthMethod Method => AuthMethod.Google;
    public bool SupportsImportance => false;
    protected override string ProviderName => "Google";
    protected override OnlineFeature Feature => OnlineFeature.Tasks;

    public async Task<IReadOnlyList<TodoList>> GetListsAsync(string accessToken, CancellationToken ct = default)
    {
        var list = new List<TodoList>();
        string? pageToken = null;
        do
        {
            var page = await GetJsonAsync($"{BaseUrl}/users/@me/lists?maxResults=100" +
                (pageToken is null ? "" : $"&pageToken={Uri.EscapeDataString(pageToken)}"), accessToken, ct).ConfigureAwait(false);
            foreach (var l in Items(page, "items"))
                list.Add(new TodoList { RemoteId = Str(l, "id"), Name = NullIfBlank(Str(l, "title")) ?? "My Tasks" });
            pageToken = Str(page, "nextPageToken");
        }
        while (pageToken is not null);
        // Google lists "My Tasks", the default list, first.
        if (list.Count > 0) list[0] = list[0] with { IsDefault = true };
        return list;
    }

    public async Task<IReadOnlyList<TodoItem>> GetTasksAsync(string accessToken, string listRemoteId, CancellationToken ct = default)
    {
        var list = new List<TodoItem>();
        string? pageToken = null;
        do
        {
            var page = await GetJsonAsync($"{BaseUrl}/lists/{Uri.EscapeDataString(listRemoteId)}/tasks" +
                "?maxResults=100&showCompleted=true&showHidden=true" +
                (pageToken is null ? "" : $"&pageToken={Uri.EscapeDataString(pageToken)}"), accessToken, ct).ConfigureAwait(false);
            foreach (var t in Items(page, "items"))
                if (!Bool(t, "deleted")) list.Add(Read(t));
            pageToken = Str(page, "nextPageToken");
        }
        while (pageToken is not null);
        return list;
    }

    public async Task<TodoItem> CreateAsync(string accessToken, string listRemoteId, TodoItem task, CancellationToken ct = default) =>
        Read(await SendJsonAsync(HttpMethod.Post, $"{BaseUrl}/lists/{Uri.EscapeDataString(listRemoteId)}/tasks", accessToken, Body(task), ct)
            .ConfigureAwait(false)) with { IsImportant = task.IsImportant };

    public async Task<TodoItem> UpdateAsync(string accessToken, string listRemoteId, TodoItem task, CancellationToken ct = default) =>
        Read(await SendJsonAsync(HttpMethod.Patch,
            $"{BaseUrl}/lists/{Uri.EscapeDataString(listRemoteId)}/tasks/{Uri.EscapeDataString(task.RemoteId!)}", accessToken, Body(task), ct)
            .ConfigureAwait(false)) with { IsImportant = task.IsImportant };

    public Task DeleteAsync(string accessToken, string listRemoteId, string taskRemoteId, CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Delete,
            $"{BaseUrl}/lists/{Uri.EscapeDataString(listRemoteId)}/tasks/{Uri.EscapeDataString(taskRemoteId)}", accessToken, null, ct);

    internal static TodoItem Read(JsonElement t) => new()
    {
        RemoteId = Str(t, "id"),
        ETag = Str(t, "etag"),
        Title = Str(t, "title") ?? "",
        Notes = NullIfBlank(Str(t, "notes")),
        // Google keeps only the day of "due", written as midnight UTC.
        Due = DateTimeOffset.TryParse(Str(t, "due"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d)
            ? DateOnly.FromDateTime(d.UtcDateTime) : null,
        IsCompleted = Str(t, "status") == "completed",
        CompletedUtc = DateTimeOffset.TryParse(Str(t, "completed"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var c) ? c : null,
        UpdatedUtc = DateTimeOffset.TryParse(Str(t, "updated"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var u) ? u : DateTimeOffset.UtcNow,
    };

    internal static Dictionary<string, object?> Body(TodoItem t) => new()
    {
        ["title"] = t.Title,
        ["notes"] = t.Notes,
        ["due"] = (t.Due is { } due ? due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T00:00:00.000Z" : null),
        ["status"] = t.IsCompleted ? "completed" : "needsAction",
        // Google fills in "completed" itself; clearing it is how a task is reopened.
        ["completed"] = t.IsCompleted ? (t.CompletedUtc ?? DateTimeOffset.UtcNow).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) : null,
    };
}
