using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Calendar;
using WinUIMail.Core.Online;

namespace WinUIMail.Core.Security;

/// <summary>Client settings from the Google Cloud Console (an OAuth client of type "Desktop app").</summary>
public sealed record GoogleOAuthOptions
{
    /// <summary>The client ID, like 1234-abc.apps.googleusercontent.com.</summary>
    public required string ClientId { get; init; }

    /// <summary>
    /// Google calls this a "client secret", but for desktop apps it is not secret: Google says it
    /// is expected to ship inside the app. The token endpoint still requires it.
    /// </summary>
    public required string ClientSecret { get; init; }

    public Uri AuthorizationEndpoint { get; init; } = new("https://accounts.google.com/o/oauth2/v2/auth");
    public Uri TokenEndpoint { get; init; } = new("https://oauth2.googleapis.com/token");

    /// <summary>How long to wait for the user to finish in the browser.</summary>
    public TimeSpan SignInTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>The page shown in the browser once sign-in is done.</summary>
    public string AppName { get; init; } = "Moth";
}

/// <summary>
/// Sign in with Google for Gmail, the way Google recommends for desktop apps: the system browser
/// opens Google's sign-in page, and Google sends the answer back to a one-time listener on
/// 127.0.0.1 (a "loopback redirect"). PKCE ties the answer to this sign-in so nothing else can use it.
/// The refresh token goes in the credential store; access tokens live in memory only.
/// </summary>
public sealed class GoogleOAuthProvider : IOAuthProvider, ICalendarAccess, IFeatureAccess
{
    /// <summary>Full Gmail access over IMAP/SMTP, plus the address and name of who signed in.</summary>
    public const string Scopes = "https://mail.google.com/ openid email profile";

    /// <summary>Read and change the user's Google calendars. Asked for separately, the first time the calendar is used.</summary>
    public const string CalendarScope = "https://www.googleapis.com/auth/calendar";

    private static readonly ServerEndpoint GmailImap = new("imap.gmail.com", 993, ConnectionSecurity.SslOnConnect);
    private static readonly ServerEndpoint GmailSmtp = new("smtp.gmail.com", 465, ConnectionSecurity.SslOnConnect);

    private readonly GoogleOAuthOptions _options;
    private readonly Func<Uri, Task> _openBrowser;
    private readonly HttpClient _http;
    private readonly TimeProvider _clock;
    private readonly ConcurrentDictionary<Guid, (string Token, DateTimeOffset Expires)> _tokens = new();
    private readonly ConcurrentDictionary<(Guid Account, string Scope), (string Token, DateTimeOffset Expires)> _scopedTokens = new();

    /// <param name="options">Client ID and secret from Google Cloud Console.</param>
    /// <param name="openBrowser">Opens a URL in the user's browser (the app uses Windows.System.Launcher).</param>
    /// <param name="http">For tests; defaults to a shared client.</param>
    /// <param name="clock">For tests.</param>
    public GoogleOAuthProvider(GoogleOAuthOptions options, Func<Uri, Task> openBrowser, HttpClient? http = null,
        TimeProvider? clock = null)
    {
        _options = options;
        _openBrowser = openBrowser;
        _http = http ?? SharedHttp;
        _clock = clock ?? TimeProvider.System;
    }

    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(30) };

    public AuthMethod Method => AuthMethod.Google;

    public async Task<OAuthSignIn> SignInAsync(CancellationToken ct = default)
    {
        // Ask again even if the user signed in before, so we always get a refresh token.
        // include_granted_scopes keeps calendar access if the user had allowed it before.
        var response = await AuthorizeAsync(Scopes,
            [("prompt", "consent select_account"), ("include_granted_scopes", "true")], ct).ConfigureAwait(false);

        var accessToken = response.GetProperty("access_token").GetString()!;
        var refreshToken = response.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;
        if (string.IsNullOrEmpty(refreshToken))
            throw new InvalidOperationException("Google didn't return a refresh token, so Moth couldn't stay signed in.");

        var claims = ReadIdToken(response.GetProperty("id_token").GetString()!);
        var email = claims.TryGetProperty("email", out var e) ? e.GetString() : null;
        if (string.IsNullOrEmpty(email))
            throw new InvalidOperationException("Google didn't share the account's email address.");
        var name = claims.TryGetProperty("name", out var n) ? n.GetString() : null;

        if (!Granted(response, "https://mail.google.com/"))
            throw new InvalidOperationException(
                "Moth needs permission to read and send your Gmail. Sign in again and tick the Gmail box on Google's page.");

        return new OAuthSignIn(email, name, accessToken, refreshToken, GmailImap, GmailSmtp);
    }

    /// <summary>
    /// Runs the browser sign-in for <paramref name="scopes"/> and returns Google's token response
    /// (access_token, refresh_token, id_token, scope).
    /// </summary>
    private async Task<JsonElement> AuthorizeAsync(string scopes, (string Key, string Value)[] extra, CancellationToken ct)
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var state = Base64Url(RandomNumberGenerator.GetBytes(16));

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var redirectUri = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";

        var authUrl = _options.AuthorizationEndpoint + "?" + Query(
            [
                ("client_id", _options.ClientId),
                ("redirect_uri", redirectUri),
                ("response_type", "code"),
                ("scope", scopes),
                ("code_challenge", CodeChallenge(verifier)),
                ("code_challenge_method", "S256"),
                ("state", state),
                // Ask for a refresh token.
                ("access_type", "offline"),
                .. extra,
            ]);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_options.SignInTimeout);

        await _openBrowser(new Uri(authUrl)).ConfigureAwait(false);
        Dictionary<string, string> query;
        try
        {
            query = await WaitForRedirectAsync(listener, state, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new SignInTimeoutException(
                $"Google sign-in wasn't finished within {_options.SignInTimeout.TotalMinutes:0} minutes. Try again.");
        }

        if (query.TryGetValue("error", out var error))
        {
            if (error == "access_denied") throw new OperationCanceledException("Google sign-in was cancelled.");
            throw new InvalidOperationException($"Google sign-in failed: {error}.");
        }

        return await PostTokenAsync(ct,
            ("code", query["code"]),
            ("client_id", _options.ClientId),
            ("client_secret", _options.ClientSecret),
            ("redirect_uri", redirectUri),
            ("grant_type", "authorization_code"),
            ("code_verifier", verifier)).ConfigureAwait(false);
    }

    public async Task<OAuthToken> GetAccessTokenAsync(MailAccount account, string? storedSecret, CancellationToken ct = default)
    {
        if (_tokens.TryGetValue(account.Id, out var cached) && cached.Expires > _clock.GetUtcNow().AddMinutes(1))
            return new OAuthToken(cached.Token);

        if (string.IsNullOrEmpty(storedSecret))
            throw new SignInRequiredException(
                $"Sign in to {account.EmailAddress} again: Settings > Add account > Sign in with Google.");

        JsonElement response;
        try
        {
            response = await PostTokenAsync(ct,
                ("client_id", _options.ClientId),
                ("client_secret", _options.ClientSecret),
                ("refresh_token", storedSecret),
                ("grant_type", "refresh_token")).ConfigureAwait(false);
        }
        catch (OAuthErrorException ex) when (ex.Error is "invalid_grant" or "unauthorized_client")
        {
            _tokens.TryRemove(account.Id, out _);
            throw new SignInRequiredException(
                $"Google needs you to sign in to {account.EmailAddress} again (Settings > Add account > Sign in with Google). " +
                "This happens every 7 days while the Google Cloud app is in Testing mode, or if Moth's access was removed.", ex);
        }

        var token = response.GetProperty("access_token").GetString()!;
        var expiresIn = response.TryGetProperty("expires_in", out var exp) ? exp.GetInt32() : 3600;
        _tokens[account.Id] = (token, _clock.GetUtcNow().AddSeconds(expiresIn));
        var newRefresh = response.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;
        return new OAuthToken(token, string.IsNullOrEmpty(newRefresh) ? null : newRefresh);
    }

    public Task SignOutAsync(MailAccount account, CancellationToken ct = default)
    {
        _tokens.TryRemove(account.Id, out _);
        foreach (var key in _scopedTokens.Keys.Where(k => k.Account == account.Id).ToList()) _scopedTokens.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    // ------------------------------------------------- calendar, contacts, tasks
    // Each is asked for separately, the first time it is used ("incremental consent"), so people who
    // only want mail never see an extra permission screen. Google's page then only asks about the new
    // part, and the new refresh token covers everything allowed so far, so it replaces the stored one.

    /// <summary>Read and change the user's Google contacts (People API).</summary>
    public const string ContactsScope = "https://www.googleapis.com/auth/contacts";

    /// <summary>Read and change the user's Google Tasks lists.</summary>
    public const string TasksScope = "https://www.googleapis.com/auth/tasks";

    public static string ScopeFor(OnlineFeature feature) => feature switch
    {
        OnlineFeature.Contacts => ContactsScope,
        OnlineFeature.Tasks => TasksScope,
        _ => throw new ArgumentOutOfRangeException(nameof(feature)),
    };

    public Task<string> GetCalendarTokenAsync(MailAccount account, string? storedSecret, CancellationToken ct = default) =>
        GetScopedTokenAsync(account, storedSecret, CalendarScope, () => new CalendarAccessRequiredException(
            $"Moth doesn't have permission to see the calendar of {account.EmailAddress} yet. Choose Connect calendar to allow it."), ct);

    public Task<string?> GrantCalendarAccessAsync(MailAccount account, CancellationToken ct = default) =>
        GrantScopeAsync(account, CalendarScope, "calendar", "Connect calendar",
            () => new CalendarAccessRequiredException("Moth still can't see your calendar: tick the calendar box on Google's page and try again."), ct);

    public Task<string> GetFeatureTokenAsync(MailAccount account, OnlineFeature feature, string? storedSecret,
        CancellationToken ct = default) =>
        GetScopedTokenAsync(account, storedSecret, ScopeFor(feature), () => new FeatureAccessRequiredException(feature,
            $"Moth doesn't have permission to see the {OnlineFeatures.Noun(feature)} of {account.EmailAddress} yet. " +
            $"Choose {OnlineFeatures.ConnectLabel(feature)} to allow it."), ct);

    public Task<string?> GrantFeatureAccessAsync(MailAccount account, OnlineFeature feature, CancellationToken ct = default) =>
        GrantScopeAsync(account, ScopeFor(feature), OnlineFeatures.Noun(feature), OnlineFeatures.ConnectLabel(feature),
            () => new FeatureAccessRequiredException(feature,
                $"Moth still can't see your {OnlineFeatures.Noun(feature)}: tick the {OnlineFeatures.Noun(feature)} box on Google's page and try again."), ct);

    private async Task<string> GetScopedTokenAsync(MailAccount account, string? storedSecret, string scope,
        Func<Exception> notAllowed, CancellationToken ct)
    {
        if (_scopedTokens.TryGetValue((account.Id, scope), out var cached) && cached.Expires > _clock.GetUtcNow().AddMinutes(1))
            return cached.Token;

        if (string.IsNullOrEmpty(storedSecret))
            throw new SignInRequiredException($"Sign in to {account.EmailAddress} again: Settings > Add account > Sign in with Google.");

        JsonElement response;
        try
        {
            response = await PostTokenAsync(ct,
                ("client_id", _options.ClientId),
                ("client_secret", _options.ClientSecret),
                ("refresh_token", storedSecret),
                ("grant_type", "refresh_token")).ConfigureAwait(false);
        }
        catch (OAuthErrorException ex) when (ex.Error is "invalid_grant" or "unauthorized_client")
        {
            throw new SignInRequiredException(
                $"Google needs you to sign in to {account.EmailAddress} again (Settings > Add account > Sign in with Google).", ex);
        }

        // The refresh token carries whatever the user allowed; without the box for this part ticked
        // the new access token only works for the other parts.
        if (!response.TryGetProperty("scope", out var granted) ||
            !(granted.GetString() ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(scope))
            throw notAllowed();

        var token = response.GetProperty("access_token").GetString()!;
        var expiresIn = response.TryGetProperty("expires_in", out var exp) ? exp.GetInt32() : 3600;
        _scopedTokens[(account.Id, scope)] = (token, _clock.GetUtcNow().AddSeconds(expiresIn));
        return token;
    }

    private async Task<string?> GrantScopeAsync(MailAccount account, string scope, string noun, string connectLabel,
        Func<Exception> notAllowed, CancellationToken ct)
    {
        var response = await AuthorizeAsync($"openid email {scope}",
            [("prompt", "consent"), ("include_granted_scopes", "true"), ("login_hint", account.EmailAddress)], ct)
            .ConfigureAwait(false);

        var email = response.TryGetProperty("id_token", out var idToken) &&
                    ReadIdToken(idToken.GetString()!).TryGetProperty("email", out var e)
            ? e.GetString()
            : null;
        if (!string.Equals(email, account.EmailAddress, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"You signed in to Google as {email ?? "a different account"}, but this {noun} belongs to {account.EmailAddress}. " +
                $"Choose {connectLabel} again and pick that account.");

        if (!Granted(response, scope)) throw notAllowed();

        var refreshToken = response.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;
        if (string.IsNullOrEmpty(refreshToken))
            throw new InvalidOperationException($"Google didn't return a refresh token, so Moth couldn't keep {noun} access.");

        var token = response.GetProperty("access_token").GetString()!;
        var expiresIn = response.TryGetProperty("expires_in", out var exp) ? exp.GetInt32() : 3600;
        _scopedTokens[(account.Id, scope)] = (token, _clock.GetUtcNow().AddSeconds(expiresIn));
        return refreshToken;
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// Accepts connections on the loopback listener until the browser arrives with our state value,
    /// answers it with a short "you can close this tab" page and returns the query parameters.
    /// Other requests (such as /favicon.ico) get a 404.
    /// </summary>
    private async Task<Dictionary<string, string>> WaitForRedirectAsync(TcpListener listener, string state, CancellationToken ct)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            await using var stream = client.GetStream();
            var requestLine = await ReadRequestLineAsync(stream, ct).ConfigureAwait(false);

            var target = requestLine?.Split(' ') is [_, var t, ..] ? t : "";
            var q = target.IndexOf('?');
            var query = q < 0 ? new Dictionary<string, string>() : ParseQuery(target[(q + 1)..]);

            if (!query.TryGetValue("state", out var s) || s != state ||
                !(query.ContainsKey("code") || query.ContainsKey("error")))
            {
                await WriteResponseAsync(stream, "404 Not Found", "Not found.", ct).ConfigureAwait(false);
                continue;
            }

            var done = query.ContainsKey("code")
                ? $"You're signed in. You can close this tab and go back to {_options.AppName}."
                : $"Sign-in didn't finish. You can close this tab and try again in {_options.AppName}.";
            await WriteResponseAsync(stream, "200 OK", done, ct).ConfigureAwait(false);
            return query;
        }
    }

    private static async Task<string?> ReadRequestLineAsync(NetworkStream stream, CancellationToken ct)
    {
        // Read the request headers (up to a blank line), keep the first line.
        var buffer = new byte[8192];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            if (Encoding.ASCII.GetString(buffer, 0, total).Contains("\r\n\r\n", StringComparison.Ordinal)) break;
        }
        var text = Encoding.ASCII.GetString(buffer, 0, total);
        var end = text.IndexOf("\r\n", StringComparison.Ordinal);
        return end < 0 ? (text.Length > 0 ? text : null) : text[..end];
    }

    private static async Task WriteResponseAsync(NetworkStream stream, string status, string message, CancellationToken ct)
    {
        var html = $"""
            <!DOCTYPE html><html><head><meta charset="utf-8"><title>{WebUtility.HtmlEncode(message)}</title></head>
            <body style="font-family:'Segoe UI',sans-serif;margin:48px;font-size:18px">{WebUtility.HtmlEncode(message)}</body></html>
            """;
        var body = Encoding.UTF8.GetBytes(html);
        var head = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(head, ct).ConfigureAwait(false);
        await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private async Task<JsonElement> PostTokenAsync(CancellationToken ct, params (string Key, string Value)[] form)
    {
        using var content = new FormUrlEncodedContent(form.Select(p => new KeyValuePair<string, string>(p.Key, p.Value)));
        using var response = await _http.PostAsync(_options.TokenEndpoint, content, ct).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        JsonElement json;
        try
        {
            json = JsonDocument.Parse(text).RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new HttpRequestException($"Google's sign-in server answered {(int)response.StatusCode} with something unexpected.");
        }

        if (!response.IsSuccessStatusCode || json.TryGetProperty("error", out _))
        {
            var error = json.TryGetProperty("error", out var e) ? e.GetString() ?? "unknown" : "unknown";
            var description = json.TryGetProperty("error_description", out var d) ? d.GetString() : null;
            throw new OAuthErrorException(error, description);
        }
        return json;
    }

    private static bool Granted(JsonElement response, string scope) =>
        !response.TryGetProperty("scope", out var s) ||
        (s.GetString() ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(scope);

    /// <summary>
    /// Reads the claims of an ID token. The signature isn't checked: the token came straight from
    /// Google's token endpoint over HTTPS, which Google says is enough for this use.
    /// </summary>
    internal static JsonElement ReadIdToken(string idToken)
    {
        var parts = idToken.Split('.');
        if (parts.Length < 2) throw new FormatException("Not a JWT.");
        return JsonDocument.Parse(FromBase64Url(parts[1])).RootElement.Clone();
    }

    internal static string CodeChallenge(string verifier) =>
        Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    internal static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }

    private static string Query(params (string Key, string Value)[] pairs) =>
        string.Join("&", pairs.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var key = Uri.UnescapeDataString((eq < 0 ? pair : pair[..eq]).Replace('+', ' '));
            var value = eq < 0 ? "" : Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
            result.TryAdd(key, value);
        }
        return result;
    }
}

/// <summary>An error answer from an OAuth token endpoint, such as invalid_grant.</summary>
public sealed class OAuthErrorException(string error, string? description)
    : Exception(description is null ? $"Sign-in error: {error}" : $"Sign-in error: {error} ({description})")
{
    public string Error { get; } = error;
}
