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

/// <summary>Answers HTTP GETs from a function of the URL, and records each request.</summary>
public sealed class FakeWebApi(Func<Uri, (HttpStatusCode Status, object Body)> answer) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add(request);
        var (status, body) = answer(request.RequestUri!);
        return Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        });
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
