using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace WinUIMail.Core.Online;

/// <summary>
/// Shared plumbing for the contacts and tasks web APIs (Microsoft Graph, Google People, Google Tasks):
/// authenticated JSON requests, paging helpers and errors.
/// </summary>
public abstract class WebApiBase
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(60) };

    protected WebApiBase(HttpClient? http) => Http = http ?? SharedHttp;

    protected HttpClient Http { get; }

    /// <summary>Name shown in error messages, such as "Microsoft".</summary>
    protected abstract string ProviderName { get; }

    /// <summary>Which part of the account this API reaches, for "didn't allow" errors.</summary>
    protected abstract OnlineFeature Feature { get; }

    protected Task<JsonElement> GetJsonAsync(string url, string accessToken, CancellationToken ct) =>
        SendJsonAsync(HttpMethod.Get, url, accessToken, null, ct);

    /// <summary>
    /// Sends a request with an optional JSON body and returns the JSON answer (an empty object for
    /// answers without a body, such as 204 No Content). A delete of something already gone (404/410) is fine.
    /// </summary>
    protected async Task<JsonElement> SendJsonAsync(HttpMethod method, string url, string accessToken, object? body,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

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
        var noun = OnlineFeatures.Noun(Feature);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new FeatureAccessRequiredException(Feature,
                $"{ProviderName} didn't allow Moth to {(method == HttpMethod.Get ? "read" : "change")} your {noun}" +
                $"{(detail is null ? "" : $" ({detail})")}. Choose {OnlineFeatures.ConnectLabel(Feature)} to allow it.");
        throw new HttpRequestException(
            $"{ProviderName} {noun} answered {(int)response.StatusCode}{(detail is null ? "" : $": {detail}")}",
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

    protected static int? Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number &&
        v.TryGetInt32(out var i)
            ? i
            : null;

    protected static JsonElement Obj(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;

    protected static IEnumerable<JsonElement> Items(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray()
            : [];

    protected static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
