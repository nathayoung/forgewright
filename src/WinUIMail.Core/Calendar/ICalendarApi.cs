using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using WinUIMail.Core.Accounts;

namespace WinUIMail.Core.Calendar;

/// <summary>Reads calendars and events from one provider's web API (Microsoft Graph or Google Calendar).</summary>
public interface ICalendarApi
{
    /// <summary>Which sign-in's accounts this API serves.</summary>
    AuthMethod Method { get; }

    /// <summary>The account's calendars. <see cref="CalendarInfo.Id"/> and <see cref="CalendarInfo.AccountId"/> are left unset.</summary>
    Task<IReadOnlyList<CalendarInfo>> GetCalendarsAsync(string accessToken, CancellationToken ct = default);

    /// <summary>
    /// Every event and repeating-event occurrence in <paramref name="window"/> for one calendar.
    /// <see cref="CalendarEvent.Id"/> and <see cref="CalendarEvent.CalendarId"/> are left unset.
    /// </summary>
    Task<IReadOnlyList<CalendarEvent>> GetEventsAsync(string accessToken, string calendarRemoteId, CalendarWindow window,
        CancellationToken ct = default);

    /// <summary>Creates an event and returns it as the server stored it.</summary>
    Task<CalendarEvent> CreateEventAsync(string accessToken, string calendarRemoteId, EventDraft draft, CancellationToken ct = default);

    /// <summary>
    /// Changes an event (for a repeating event's occurrence, only that occurrence) and returns it as
    /// the server stored it.
    /// </summary>
    Task<CalendarEvent> UpdateEventAsync(string accessToken, string calendarRemoteId, string eventRemoteId, EventDraft draft,
        CancellationToken ct = default);

    /// <summary>Deletes an event (for a repeating event's occurrence, only that occurrence). Gone already is fine.</summary>
    Task DeleteEventAsync(string accessToken, string calendarRemoteId, string eventRemoteId, CancellationToken ct = default);

    /// <summary>Answers an invitation (Accepted, Tentative or Declined) and lets the organizer know.</summary>
    Task RespondAsync(string accessToken, string calendarRemoteId, string eventRemoteId, EventResponse response,
        CancellationToken ct = default);
}

/// <summary>Shared plumbing for the calendar web APIs: authenticated GETs, paging and errors.</summary>
public abstract class CalendarApiBase
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(60) };

    protected CalendarApiBase(HttpClient? http) => Http = http ?? SharedHttp;

    protected HttpClient Http { get; }

    /// <summary>Name shown in error messages, such as "Microsoft".</summary>
    protected abstract string ProviderName { get; }

    protected Task<JsonElement> GetJsonAsync(string url, string accessToken, CancellationToken ct,
        params (string Name, string Value)[] headers) =>
        SendJsonAsync(HttpMethod.Get, url, accessToken, null, ct, headers);

    /// <summary>
    /// Sends a request with an optional JSON body and returns the JSON answer (an empty object for
    /// answers without a body, such as 204 No Content). A delete of something already gone (404/410) is fine.
    /// </summary>
    protected async Task<JsonElement> SendJsonAsync(HttpMethod method, string url, string accessToken, object? body,
        CancellationToken ct, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);

        using var response = await Http.SendAsync(request, ct).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        JsonElement json = default;
        try
        {
            if (text.Length > 0) json = JsonDocument.Parse(text).RootElement.Clone();
        }
        catch (JsonException) { }

        if (response.IsSuccessStatusCode && json.ValueKind == JsonValueKind.Object) return json;
        if (response.IsSuccessStatusCode && text.Length == 0) return EmptyObject;
        if (method == HttpMethod.Delete && response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            return EmptyObject;

        var detail = ErrorMessage(json);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new CalendarAccessRequiredException(
                $"{ProviderName} didn't allow Moth to {(method == HttpMethod.Get ? "read" : "change")} this calendar" +
                $"{(detail is null ? "" : $" ({detail})")}. Choose Connect calendar to allow it.");
        throw new HttpRequestException(
            $"{ProviderName} calendar answered {(int)response.StatusCode}{(detail is null ? "" : $": {detail}")}",
            null, response.StatusCode);
    }

    private static readonly JsonElement EmptyObject = JsonDocument.Parse("{}").RootElement.Clone();

    /// <summary>Both Graph and Google put the reason in error.message.</summary>
    private static string? ErrorMessage(JsonElement json) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object &&
        e.TryGetProperty("message", out var m)
            ? m.GetString()
            : null;

    protected static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    protected static bool Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    protected static JsonElement Obj(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;

    protected static IEnumerable<JsonElement> Items(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray()
            : [];

    protected static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
