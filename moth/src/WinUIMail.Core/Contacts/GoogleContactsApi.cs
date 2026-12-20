using System.Text.Json;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Online;

namespace WinUIMail.Core.Contacts;

/// <summary>Google Contacts, through the Google People API.</summary>
public sealed class GoogleContactsApi(HttpClient? http = null) : WebApiBase(http), IContactsApi
{
    public const string BaseUrl = "https://people.googleapis.com/v1";

    private const string PersonFields = "names,emailAddresses,phoneNumbers,organizations,birthdays,biographies,addresses";

    public AuthMethod Method => AuthMethod.Google;
    protected override string ProviderName => "Google";
    protected override OnlineFeature Feature => OnlineFeature.Contacts;

    public async Task<IReadOnlyList<Contact>> GetContactsAsync(string accessToken, CancellationToken ct = default)
    {
        var list = new List<Contact>();
        string? pageToken = null;
        do
        {
            var url = $"{BaseUrl}/people/me/connections?personFields={PersonFields}&pageSize=1000" +
                      (pageToken is null ? "" : $"&pageToken={Uri.EscapeDataString(pageToken)}");
            var page = await GetJsonAsync(url, accessToken, ct).ConfigureAwait(false);
            foreach (var p in Items(page, "connections")) list.Add(Read(p));
            pageToken = Str(page, "nextPageToken");
        }
        while (pageToken is not null);
        return list;
    }

    public async Task<Contact> CreateAsync(string accessToken, Contact contact, CancellationToken ct = default)
    {
        var json = await SendJsonAsync(HttpMethod.Post, $"{BaseUrl}/people:createContact?personFields={PersonFields}",
            accessToken, Body(null, contact, out _), ct).ConfigureAwait(false);
        return Read(json);
    }

    public async Task<Contact> UpdateAsync(string accessToken, Contact original, Contact changed, CancellationToken ct = default)
    {
        var body = Body(original, changed, out var mask);
        if (mask.Count == 0) return changed;
        body["etag"] = original.ETag;
        var json = await SendJsonAsync(HttpMethod.Patch,
            $"{BaseUrl}/{original.RemoteId}:updateContact?updatePersonFields={string.Join(",", mask)}&personFields={PersonFields}",
            accessToken, body, ct).ConfigureAwait(false);
        return Read(json);
    }

    public Task DeleteAsync(string accessToken, Contact contact, CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Delete, $"{BaseUrl}/{contact.RemoteId}:deleteContact", accessToken, null, ct);

    internal static Contact Read(JsonElement p)
    {
        var name = Items(p, "names").FirstOrDefault();
        var org = Items(p, "organizations").FirstOrDefault();
        var bday = Obj(Items(p, "birthdays").FirstOrDefault(), "date");
        DateOnly? birthday = null;
        if (Int(bday, "month") is { } m and >= 1 and <= 12 && Int(bday, "day") is { } d and >= 1 and <= 31)
        {
            // Google allows a birthday without a year; Moth keeps those as year 1 and doesn't show the year.
            var year = Int(bday, "year") is { } y and > 0 ? y : 1;
            if (d <= DateTime.DaysInMonth(year, m)) birthday = new DateOnly(year, m, d);
        }

        return new Contact
        {
            RemoteId = Str(p, "resourceName"),
            ETag = Str(p, "etag"),
            DisplayName = NullIfBlank(Str(name, "displayName")) ?? "",
            GivenName = NullIfBlank(Str(name, "givenName")),
            Surname = NullIfBlank(Str(name, "familyName")),
            Company = NullIfBlank(Str(org, "name")),
            JobTitle = NullIfBlank(Str(org, "title")),
            Notes = NullIfBlank(Str(Items(p, "biographies").FirstOrDefault(), "value")),
            Birthday = birthday,
            Emails = Labeled(p, "emailAddresses", "value"),
            Phones = Labeled(p, "phoneNumbers", "value"),
            Addresses = Labeled(p, "addresses", "formattedValue"),
        };
    }

    private static IReadOnlyList<LabeledValue> Labeled(JsonElement p, string field, string valueName) =>
        Items(p, field)
            .Select(e => (Value: NullIfBlank(Str(e, valueName)), Label: NullIfBlank(Str(e, "formattedType")) ?? Capital(Str(e, "type"))))
            .Where(v => v.Value is not null)
            .Select(v => new LabeledValue(v.Value!, v.Label))
            .ToList();

    private static string? Capital(string? s) => string.IsNullOrWhiteSpace(s) ? null : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>
    /// The Person JSON for a new contact, or for the parts of an existing one that changed. <paramref name="mask"/>
    /// lists those parts (Google's updatePersonFields); anything not in it is left as it is online.
    /// </summary>
    internal static Dictionary<string, object?> Body(Contact? original, Contact c, out List<string> mask)
    {
        var body = new Dictionary<string, object?>();
        mask = [];

        if (original is null || original.GivenName != c.GivenName || original.Surname != c.Surname || original.DisplayName != c.DisplayName)
        {
            // Google builds the display name from the parts; a name typed only as one line goes in as given name.
            var given = c.GivenName ?? (c.Surname is null ? NullIfBlank(c.DisplayName) : null);
            body["names"] = new[] { new { givenName = given, familyName = c.Surname } };
            mask.Add("names");
        }

        if (original is null || original.Company != c.Company || original.JobTitle != c.JobTitle)
        {
            body["organizations"] = c.Company is null && c.JobTitle is null
                ? Array.Empty<object>()
                : new object[] { new { name = c.Company, title = c.JobTitle } };
            mask.Add("organizations");
        }

        if (original is null || original.Notes != c.Notes)
        {
            body["biographies"] = c.Notes is null ? Array.Empty<object>() : new object[] { new { value = c.Notes, contentType = "TEXT_PLAIN" } };
            mask.Add("biographies");
        }

        if (original is null || original.Birthday != c.Birthday)
        {
            body["birthdays"] = c.Birthday is { } b
                ? new object[] { new { date = b.Year > 1 ? (object)new { year = b.Year, month = b.Month, day = b.Day } : new { month = b.Month, day = b.Day } } }
                : Array.Empty<object>();
            mask.Add("birthdays");
        }

        if (original is null || !original.Emails.SequenceEqual(c.Emails))
        {
            body["emailAddresses"] = c.Emails.Select(e => new { value = e.Value, type = TypeOf(e.Label) }).ToList();
            mask.Add("emailAddresses");
        }

        if (original is null || !original.Phones.SequenceEqual(c.Phones))
        {
            body["phoneNumbers"] = c.Phones.Select(e => new { value = e.Value, type = TypeOf(e.Label) }).ToList();
            mask.Add("phoneNumbers");
        }

        if (original is null || !original.Addresses.SequenceEqual(c.Addresses))
        {
            body["addresses"] = c.Addresses.Select(e => new { formattedValue = e.Value, streetAddress = e.Value, type = TypeOf(e.Label) }).ToList();
            mask.Add("addresses");
        }

        if (original is null) mask.Clear();
        return body;
    }

    /// <summary>Google's type words are lower case: "home", "work", "mobile"; anything else is kept as typed.</summary>
    private static string? TypeOf(string? label) => label?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        "home" or "work" or "mobile" or "other" or "main" => label.Trim().ToLowerInvariant(),
        _ => label.Trim(),
    };
}
