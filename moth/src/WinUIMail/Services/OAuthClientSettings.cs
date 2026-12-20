using System.Text.Json;

namespace WinUIMail.Services;

/// <summary>
/// The app's IDs with Microsoft and Google, read from oauth-clients.json next to the app.
/// That file isn't in git (see docs/sign-in-setup.md for how to make it): the IDs aren't secret,
/// but keeping them out of the repo means GitHub's secret scanner doesn't flag Google's
/// "client secret", and anyone else building the code registers their own app.
/// A missing file or empty value turns that sign-in button off.
/// </summary>
public sealed record OAuthClientSettings(string? MicrosoftClientId, string? GoogleClientId, string? GoogleClientSecret)
{
    public const string FileName = "oauth-clients.json";

    public static OAuthClientSettings Load(string directory)
    {
        var path = Path.Combine(directory, FileName);
        if (!File.Exists(path)) return new(null, null, null);

        using var json = JsonDocument.Parse(File.ReadAllText(path),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = json.RootElement;
        return new(
            Read(root, "microsoft", "clientId"),
            Read(root, "google", "clientId"),
            Read(root, "google", "clientSecret"));
    }

    private static string? Read(JsonElement root, string section, string key) =>
        root.TryGetProperty(section, out var s) && s.ValueKind == JsonValueKind.Object &&
        s.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String &&
        v.GetString() is { Length: > 0 } value && !value.StartsWith('<')
            ? value.Trim()
            : null;
}
