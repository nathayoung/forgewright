using System.Net;
using System.Text;
using System.Text.Json;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Calendar;

namespace WinUIMail.Core.Tests.Calendar;

/// <summary>A CalendarStore in a fresh temp file, deleted on dispose.</summary>
public sealed class TempCalendarStore : IAsyncDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("moth-calendar-tests-").FullName;
    public CalendarStore Store { get; }

    private TempCalendarStore() => Store = new CalendarStore(Path.Combine(_dir, "calendar.db"));

    public static async Task<TempCalendarStore> CreateAsync()
    {
        var t = new TempCalendarStore();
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

/// <summary>Answers HTTP requests from a function of the request, and records each request and its body.</summary>
public sealed class FakeWebApi : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, (HttpStatusCode Status, object? Body)> _answer;

    public FakeWebApi(Func<Uri, (HttpStatusCode Status, object Body)> answer) => _answer = r => answer(r.RequestUri!);
    private FakeWebApi(Func<HttpRequestMessage, (HttpStatusCode Status, object? Body)> answer, bool _) => _answer = answer;

    /// <summary>For answers that depend on the method or body, not only the URL.</summary>
    public static FakeWebApi ByRequest(Func<HttpRequestMessage, (HttpStatusCode Status, object? Body)> answer) => new(answer, true);

    public List<HttpRequestMessage> Requests { get; } = [];

    /// <summary>Request bodies as parsed JSON (default when there was none), in order.</summary>
    public List<JsonElement> Bodies { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add(request);
        Bodies.Add(request.Content is null ? default : JsonDocument.Parse(await request.Content.ReadAsStringAsync(ct)).RootElement.Clone());
        var (status, body) = _answer(request);
        return new HttpResponseMessage(status)
        {
            Content = body is null ? new StringContent("") : new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
    }
}

/// <summary>Calendar token source for tests: hands out a fixed token, or throws what it's told to.</summary>
public sealed class FakeCalendarAccess(AuthMethod method) : ICalendarAccess
{
    public AuthMethod Method => method;
    public Exception? Throw { get; set; }
    public string? GrantSecret { get; set; } = "new-refresh-token";
    public List<string?> SecretsSeen { get; } = [];
    public int Grants { get; private set; }

    public Task<string> GetCalendarTokenAsync(MailAccount account, string? storedSecret, CancellationToken ct = default)
    {
        SecretsSeen.Add(storedSecret);
        return Throw is null ? Task.FromResult("token-" + account.EmailAddress) : Task.FromException<string>(Throw);
    }

    public Task<string?> GrantCalendarAccessAsync(MailAccount account, CancellationToken ct = default)
    {
        Grants++;
        Throw = null;
        return Task.FromResult(GrantSecret);
    }
}

/// <summary>An in-memory calendar provider.</summary>
public sealed class FakeCalendarApi(AuthMethod method) : ICalendarApi
{
    public AuthMethod Method => method;
    public List<CalendarInfo> Calendars { get; } = [];
    public Dictionary<string, List<CalendarEvent>> Events { get; } = [];
    public List<CalendarWindow> WindowsAsked { get; } = [];

    public Task<IReadOnlyList<CalendarInfo>> GetCalendarsAsync(string accessToken, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<CalendarInfo>>(Calendars.ToList());

    public Task<IReadOnlyList<CalendarEvent>> GetEventsAsync(string accessToken, string calendarRemoteId, CalendarWindow window,
        CancellationToken ct = default)
    {
        WindowsAsked.Add(window);
        return Task.FromResult<IReadOnlyList<CalendarEvent>>(
            Events.TryGetValue(calendarRemoteId, out var list) ? list.ToList() : []);
    }

    public List<string> Calls { get; } = [];
    public List<EventDraft> Drafts { get; } = [];
    public Exception? ThrowOnWrite { get; set; }

    private CalendarEvent FromDraft(string id, EventDraft d) => new()
    {
        RemoteId = id, Title = d.Title, Location = d.Location, Description = d.Description, IsAllDay = d.IsAllDay,
        StartUtc = d.IsAllDay ? new DateTimeOffset(d.StartDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : d.StartUtc,
        EndUtc = d.IsAllDay ? new DateTimeOffset(d.LastDate.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : d.EndUtc,
        MyResponse = EventResponse.Organizer,
    };

    public Task<CalendarEvent> CreateEventAsync(string accessToken, string calendarRemoteId, EventDraft draft, CancellationToken ct = default)
    {
        if (ThrowOnWrite is { } ex) return Task.FromException<CalendarEvent>(ex);
        Calls.Add($"create {calendarRemoteId}");
        Drafts.Add(draft);
        return Task.FromResult(FromDraft("new-" + Calls.Count, draft));
    }

    public Task<CalendarEvent> UpdateEventAsync(string accessToken, string calendarRemoteId, string eventRemoteId, EventDraft draft,
        CancellationToken ct = default)
    {
        if (ThrowOnWrite is { } ex) return Task.FromException<CalendarEvent>(ex);
        Calls.Add($"update {calendarRemoteId} {eventRemoteId}");
        Drafts.Add(draft);
        return Task.FromResult(FromDraft(eventRemoteId, draft));
    }

    public Task DeleteEventAsync(string accessToken, string calendarRemoteId, string eventRemoteId, CancellationToken ct = default)
    {
        if (ThrowOnWrite is { } ex) return Task.FromException(ex);
        Calls.Add($"delete {calendarRemoteId} {eventRemoteId}");
        return Task.CompletedTask;
    }

    public Task RespondAsync(string accessToken, string calendarRemoteId, string eventRemoteId, EventResponse response,
        CancellationToken ct = default)
    {
        if (ThrowOnWrite is { } ex) return Task.FromException(ex);
        Calls.Add($"respond {calendarRemoteId} {eventRemoteId} {response}");
        return Task.CompletedTask;
    }
}

public static class Ev
{
    public static CalendarEvent At(string id, string startUtc, string endUtc, string title = "Event") => new()
    {
        RemoteId = id,
        Title = title,
        StartUtc = DateTimeOffset.Parse(startUtc + "Z"),
        EndUtc = DateTimeOffset.Parse(endUtc + "Z"),
    };

    public static CalendarEvent AllDay(string id, string firstDay, int days = 1, string title = "All day")
    {
        var start = new DateTimeOffset(DateTime.Parse(firstDay), TimeSpan.Zero);
        return new CalendarEvent { RemoteId = id, Title = title, StartUtc = start, EndUtc = start.AddDays(days), IsAllDay = true };
    }
}
