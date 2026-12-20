using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Security;

namespace WinUIMail.Core.Tests;

public class GoogleOAuthProviderTests
{
    private static readonly GoogleOAuthOptions Options = new()
    {
        ClientId = "client-1.apps.googleusercontent.com",
        ClientSecret = "not-really-secret",
        AuthorizationEndpoint = new Uri("https://accounts.example/auth"),
        TokenEndpoint = new Uri("https://oauth.example/token"),
        SignInTimeout = TimeSpan.FromSeconds(20),
    };

    private static readonly MailAccount Account = TestAccounts.Create(email: "me@gmail.com") with { Auth = AuthMethod.Google };

    /// <summary>Stands in for Google's token endpoint and records the forms it receives.</summary>
    private sealed class TokenEndpoint(Func<Dictionary<string, string>, (HttpStatusCode, object)> answer) : HttpMessageHandler
    {
        public List<Dictionary<string, string>> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var form = (await request.Content!.ReadAsStringAsync(ct)).Split('&')
                .Select(p => p.Split('='))
                .ToDictionary(p => WebUtility.UrlDecode(p[0]), p => WebUtility.UrlDecode(p[1]));
            Requests.Add(form);
            var (status, body) = answer(form);
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            };
        }
    }

    private static string IdToken(object claims) =>
        "eyJhbGciOiJub25lIn0." + GoogleOAuthProvider.Base64Url(JsonSerializer.SerializeToUtf8Bytes(claims)) + ".sig";

    private static Dictionary<string, string> QueryOf(Uri uri) =>
        uri.Query.TrimStart('?').Split('&').Select(p => p.Split('='))
            .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1]));

    /// <summary>Plays the browser: checks the sign-in URL, then visits the loopback redirect like Google would.</summary>
    private static Func<Uri, Task> Browser(Func<Dictionary<string, string>, string> redirectQuery, List<Dictionary<string, string>> seen) =>
        async uri =>
        {
            var q = QueryOf(uri);
            seen.Add(q);
            _ = Task.Run(async () =>
            {
                using var http = new HttpClient();
                // A stray request first, as browsers do.
                try { await http.GetAsync(q["redirect_uri"] + "favicon.ico"); } catch (HttpRequestException) { }
                await http.GetAsync(q["redirect_uri"] + "?" + redirectQuery(q));
            });
            await Task.CompletedTask;
        };

    [Fact]
    public void Code_challenge_matches_RFC_7636_example() =>
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM",
            GoogleOAuthProvider.CodeChallenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));

    [Fact]
    public async Task SignIn_runs_the_browser_flow_and_returns_the_mailbox()
    {
        var seen = new List<Dictionary<string, string>>();
        var endpoint = new TokenEndpoint(_ => (HttpStatusCode.OK, new
        {
            access_token = "at-1",
            refresh_token = "rt-1",
            expires_in = 3599,
            scope = "openid https://mail.google.com/ https://www.googleapis.com/auth/userinfo.email",
            id_token = IdToken(new { email = "me@gmail.com", name = "Me Myself" }),
        }));
        var provider = new GoogleOAuthProvider(Options, Browser(q => $"state={q["state"]}&code=the-code&scope=x", seen),
            new HttpClient(endpoint));

        var result = await provider.SignInAsync();

        Assert.Equal("me@gmail.com", result.EmailAddress);
        Assert.Equal("Me Myself", result.DisplayName);
        Assert.Equal("at-1", result.AccessToken);
        Assert.Equal("rt-1", result.SecretToStore);
        Assert.Equal("imap.gmail.com", result.Imap.Host);
        Assert.DoesNotContain("at-1", result.ToString());

        var auth = Assert.Single(seen);
        Assert.Equal(Options.ClientId, auth["client_id"]);
        Assert.Equal("S256", auth["code_challenge_method"]);
        Assert.Equal("offline", auth["access_type"]);
        Assert.Contains("https://mail.google.com/", auth["scope"]);
        Assert.StartsWith("http://127.0.0.1:", auth["redirect_uri"]);

        var exchange = Assert.Single(endpoint.Requests);
        Assert.Equal("authorization_code", exchange["grant_type"]);
        Assert.Equal("the-code", exchange["code"]);
        Assert.Equal(auth["redirect_uri"], exchange["redirect_uri"]);
        Assert.Equal(auth["code_challenge"], GoogleOAuthProvider.CodeChallenge(exchange["code_verifier"]));
        Assert.Equal(Options.ClientSecret, exchange["client_secret"]);
    }

    [Fact]
    public async Task SignIn_ignores_a_redirect_with_the_wrong_state()
    {
        var options = Options with { SignInTimeout = TimeSpan.FromSeconds(2) };
        var provider = new GoogleOAuthProvider(options, Browser(_ => "state=forged&code=evil", []),
            new HttpClient(new TokenEndpoint(_ => throw new InvalidOperationException("must not be called"))));

        await Assert.ThrowsAsync<SignInTimeoutException>(() => provider.SignInAsync());
    }

    [Fact]
    public async Task SignIn_cancelled_in_the_browser_is_a_cancellation()
    {
        var provider = new GoogleOAuthProvider(Options, Browser(q => $"state={q["state"]}&error=access_denied", []),
            new HttpClient(new TokenEndpoint(_ => throw new InvalidOperationException("must not be called"))));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.SignInAsync());
    }

    [Fact]
    public async Task SignIn_without_Gmail_permission_explains_what_to_tick()
    {
        var endpoint = new TokenEndpoint(_ => (HttpStatusCode.OK, new
        {
            access_token = "at", refresh_token = "rt", scope = "openid email",
            id_token = IdToken(new { email = "me@gmail.com" }),
        }));
        var provider = new GoogleOAuthProvider(Options, Browser(q => $"state={q["state"]}&code=c", []), new HttpClient(endpoint));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.SignInAsync());
        Assert.Contains("Gmail", ex.Message);
    }

    [Fact]
    public async Task Access_tokens_are_refreshed_and_cached_until_they_near_expiry()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-20T10:00:00Z"));
        var n = 0;
        var endpoint = new TokenEndpoint(_ => (HttpStatusCode.OK, new { access_token = $"at-{++n}", expires_in = 3600 }));
        var provider = new GoogleOAuthProvider(Options, _ => Task.CompletedTask, new HttpClient(endpoint), clock);

        Assert.Equal("at-1", (await provider.GetAccessTokenAsync(Account, "rt")).AccessToken);
        clock.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal("at-1", (await provider.GetAccessTokenAsync(Account, "rt")).AccessToken);
        clock.Advance(TimeSpan.FromMinutes(29.5));
        Assert.Equal("at-2", (await provider.GetAccessTokenAsync(Account, "rt")).AccessToken);

        Assert.All(endpoint.Requests, r =>
        {
            Assert.Equal("refresh_token", r["grant_type"]);
            Assert.Equal("rt", r["refresh_token"]);
        });
    }

    [Fact]
    public async Task Revoked_or_expired_refresh_token_asks_to_sign_in_again()
    {
        var endpoint = new TokenEndpoint(_ => (HttpStatusCode.BadRequest,
            new { error = "invalid_grant", error_description = "Token has been expired or revoked." }));
        var provider = new GoogleOAuthProvider(Options, _ => Task.CompletedTask, new HttpClient(endpoint));

        var ex = await Assert.ThrowsAsync<SignInRequiredException>(() => provider.GetAccessTokenAsync(Account, "rt"));
        Assert.Contains("me@gmail.com", ex.Message);
    }

    [Fact]
    public async Task Missing_refresh_token_asks_to_sign_in_again() =>
        await Assert.ThrowsAsync<SignInRequiredException>(() =>
            new GoogleOAuthProvider(Options, _ => Task.CompletedTask).GetAccessTokenAsync(Account, null));

    // ---------------------------------------------------------------- calendar

    [Fact]
    public async Task Calendar_token_requires_the_calendar_scope()
    {
        var scope = "https://mail.google.com/ openid";
        var endpoint = new TokenEndpoint(_ => (HttpStatusCode.OK, new { access_token = "at", expires_in = 3600, scope }));
        var provider = new GoogleOAuthProvider(Options, _ => Task.CompletedTask, new HttpClient(endpoint));

        await Assert.ThrowsAsync<WinUIMail.Core.Calendar.CalendarAccessRequiredException>(() =>
            provider.GetCalendarTokenAsync(Account, "rt"));

        scope += " " + GoogleOAuthProvider.CalendarScope;
        Assert.Equal("at", await provider.GetCalendarTokenAsync(Account, "rt"));
        Assert.Equal("at", await provider.GetCalendarTokenAsync(Account, "rt")); // cached
        Assert.Equal(2, endpoint.Requests.Count);
    }

    [Fact]
    public async Task Calendar_token_with_revoked_sign_in_asks_to_sign_in_again()
    {
        var endpoint = new TokenEndpoint(_ => (HttpStatusCode.BadRequest, new { error = "invalid_grant" }));
        var provider = new GoogleOAuthProvider(Options, _ => Task.CompletedTask, new HttpClient(endpoint));
        await Assert.ThrowsAsync<SignInRequiredException>(() => provider.GetCalendarTokenAsync(Account, "rt"));
    }

    [Fact]
    public async Task Granting_calendar_access_asks_only_for_the_calendar_and_returns_the_new_refresh_token()
    {
        var seen = new List<Dictionary<string, string>>();
        var endpoint = new TokenEndpoint(_ => (HttpStatusCode.OK, new
        {
            access_token = "cal-at",
            refresh_token = "rt-both",
            expires_in = 3599,
            scope = "openid https://mail.google.com/ " + GoogleOAuthProvider.CalendarScope,
            id_token = IdToken(new { email = "Me@gmail.com" }),
        }));
        var provider = new GoogleOAuthProvider(Options, Browser(q => $"state={q["state"]}&code=c", seen), new HttpClient(endpoint));

        Assert.Equal("rt-both", await provider.GrantCalendarAccessAsync(Account));

        var q = Assert.Single(seen);
        Assert.Contains(GoogleOAuthProvider.CalendarScope, q["scope"]);
        Assert.DoesNotContain("mail.google.com", q["scope"]);
        Assert.Equal("true", q["include_granted_scopes"]);
        Assert.Equal("me@gmail.com", q["login_hint"]);
        Assert.Equal("cal-at", await provider.GetCalendarTokenAsync(Account, "rt-both")); // no extra refresh
        Assert.Single(endpoint.Requests);
    }

    [Fact]
    public async Task Granting_calendar_access_for_a_different_Google_account_is_refused()
    {
        var endpoint = new TokenEndpoint(_ => (HttpStatusCode.OK, new
        {
            access_token = "x", refresh_token = "y", expires_in = 3599,
            scope = GoogleOAuthProvider.CalendarScope,
            id_token = IdToken(new { email = "someone-else@gmail.com" }),
        }));
        var provider = new GoogleOAuthProvider(Options, Browser(q => $"state={q["state"]}&code=c", []), new HttpClient(endpoint));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GrantCalendarAccessAsync(Account));
        Assert.Contains("someone-else@gmail.com", ex.Message);
    }

    // ---------------------------------------------------------------- contacts and tasks

    [Fact]
    public async Task Feature_tokens_need_their_own_scope_and_are_cached_per_feature()
    {
        var scope = "https://mail.google.com/ " + GoogleOAuthProvider.ContactsScope;
        var endpoint = new TokenEndpoint(_ => (HttpStatusCode.OK, new { access_token = "at", expires_in = 3600, scope }));
        var provider = new GoogleOAuthProvider(Options, _ => Task.CompletedTask, new HttpClient(endpoint));

        Assert.Equal("at", await provider.GetFeatureTokenAsync(Account, WinUIMail.Core.Online.OnlineFeature.Contacts, "rt"));
        Assert.Equal("at", await provider.GetFeatureTokenAsync(Account, WinUIMail.Core.Online.OnlineFeature.Contacts, "rt"));
        var ex = await Assert.ThrowsAsync<WinUIMail.Core.Online.FeatureAccessRequiredException>(() =>
            provider.GetFeatureTokenAsync(Account, WinUIMail.Core.Online.OnlineFeature.Tasks, "rt"));
        Assert.Equal(WinUIMail.Core.Online.OnlineFeature.Tasks, ex.Feature);
        Assert.Contains("Connect tasks", ex.Message);
        Assert.Equal(2, endpoint.Requests.Count);
    }

    [Fact]
    public async Task Granting_contacts_asks_only_for_contacts()
    {
        var seen = new List<Dictionary<string, string>>();
        var endpoint = new TokenEndpoint(_ => (HttpStatusCode.OK, new
        {
            access_token = "c-at", refresh_token = "rt-all", expires_in = 3599,
            scope = "openid " + GoogleOAuthProvider.ContactsScope,
            id_token = IdToken(new { email = "me@gmail.com" }),
        }));
        var provider = new GoogleOAuthProvider(Options, Browser(q => $"state={q["state"]}&code=c", seen), new HttpClient(endpoint));

        Assert.Equal("rt-all", await provider.GrantFeatureAccessAsync(Account, WinUIMail.Core.Online.OnlineFeature.Contacts));
        Assert.Contains(GoogleOAuthProvider.ContactsScope, seen[0]["scope"]);
        Assert.DoesNotContain(GoogleOAuthProvider.CalendarScope, seen[0]["scope"]);
    }
}
