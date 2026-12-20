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
}

/// <summary>Shared plumbing for the calendar web APIs: authenticated GETs, paging and errors.</summary>
public abstract class CalendarApiBase
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(60) };

    protected CalendarApiBase(HttpClient? http) => Http = http ?? SharedHttp;

    protected HttpClient Http { get; }

    /// <summary>Name shown in error messages, such as "Microsoft".</summary>
    protected abstract string ProviderName { get; }

    protected async Task<JsonElement> GetJsonAsync(string url, string accessToken, CancellationToken ct,
        params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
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

        var detail = ErrorMessage(json);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new CalendarAccessRequiredException(
                $"{ProviderName} didn't allow Moth to read this calendar{(detail is null ? "" : $" ({detail})")}. " +
                "Choose Connect calendar to allow it.");
        throw new HttpRequestException(
            $"{ProviderName} calendar answered {(int)response.StatusCode}{(detail is null ? "" : $": {detail}")}",
            null, response.StatusCode);
    }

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
