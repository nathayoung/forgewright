using System.Globalization;
using System.Text.Json;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Online;

namespace WinUIMail.Core.Contacts;

/// <summary>Contacts of Outlook.com, Hotmail, MSN, Live and Microsoft 365 accounts, through Microsoft Graph.</summary>
public sealed class GraphContactsApi(HttpClient? http = null) : WebApiBase(http), IContactsApi
{
    public const string BaseUrl = "https://graph.microsoft.com/v1.0";

    private const string Fields =
        "id,changeKey,displayName,givenName,surname,companyName,jobTitle,birthday,personalNotes,emailAddresses," +
        "mobilePhone,homePhones,businessPhones,homeAddress,businessAddress,otherAddress";

    public AuthMethod Method => AuthMethod.Microsoft;
    protected override string ProviderName => "Microsoft";
    protected override OnlineFeature Feature => OnlineFeature.Contacts;

    // Graph keeps phones and postal addresses in fixed slots; these are the labels Moth shows for them.
    public const string Mobile = "Mobile";
    public const string Home = "Home";
    public const string Work = "Work";
    public const string Other = "Other";

    public async Task<IReadOnlyList<Contact>> GetContactsAsync(string accessToken, CancellationToken ct = default)
    {
        var list = new List<Contact>();
        string? url = $"{BaseUrl}/me/contacts?$top=500&$select={Fields}";
        while (url is not null)
        {
            var page = await GetJsonAsync(url, accessToken, ct).ConfigureAwait(false);
            foreach (var c in Items(page, "value")) list.Add(Read(c));
            url = Str(page, "@odata.nextLink");
        }
        return list;
    }

    public async Task<Contact> CreateAsync(string accessToken, Contact contact, CancellationToken ct = default)
    {
        var json = await SendJsonAsync(HttpMethod.Post, $"{BaseUrl}/me/contacts", accessToken, Body(null, contact), ct)
            .ConfigureAwait(false);
        return Read(json);
    }

    public async Task<Contact> UpdateAsync(string accessToken, Contact original, Contact changed, CancellationToken ct = default)
    {
        var json = await SendJsonAsync(HttpMethod.Patch, $"{BaseUrl}/me/contacts/{Uri.EscapeDataString(original.RemoteId!)}",
            accessToken, Body(original, changed), ct).ConfigureAwait(false);
        return Read(json);
    }

    public Task DeleteAsync(string accessToken, Contact contact, CancellationToken ct = default) =>
        SendJsonAsync(HttpMethod.Delete, $"{BaseUrl}/me/contacts/{Uri.EscapeDataString(contact.RemoteId!)}", accessToken, null, ct);

    internal static Contact Read(JsonElement c)
    {
        var phones = new List<LabeledValue>();
        if (NullIfBlank(Str(c, "mobilePhone")) is { } mobile) phones.Add(new(mobile, Mobile));
        phones.AddRange(Items(c, "homePhones").Select(p => p.GetString()).OfType<string>().Where(p => p.Trim().Length > 0)
            .Select(p => new LabeledValue(p.Trim(), Home)));
        phones.AddRange(Items(c, "businessPhones").Select(p => p.GetString()).OfType<string>().Where(p => p.Trim().Length > 0)
            .Select(p => new LabeledValue(p.Trim(), Work)));

        var addresses = new List<LabeledValue>();
        foreach (var (field, label) in new[] { ("homeAddress", Home), ("businessAddress", Work), ("otherAddress", Other) })
            if (FormatAddress(Obj(c, field)) is { } text) addresses.Add(new(text, label));

        DateOnly? birthday = DateTimeOffset.TryParse(Str(c, "birthday"), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var b) ? DateOnly.FromDateTime(b.UtcDateTime) : null;

        return new Contact
        {
            RemoteId = Str(c, "id"),
            ETag = Str(c, "changeKey"),
            DisplayName = NullIfBlank(Str(c, "displayName")) ?? "",
            GivenName = NullIfBlank(Str(c, "givenName")),
            Surname = NullIfBlank(Str(c, "surname")),
            Company = NullIfBlank(Str(c, "companyName")),
            JobTitle = NullIfBlank(Str(c, "jobTitle")),
            Notes = NullIfBlank(Str(c, "personalNotes")),
            Birthday = birthday,
            Emails = Items(c, "emailAddresses")
                .Select(e => NullIfBlank(Str(e, "address")))
                .OfType<string>()
                .Select(a => new LabeledValue(a))
                .ToList(),
            Phones = phones,
            Addresses = addresses,
        };
    }

    /// <summary>"1 Main St, Springfield, IL 62701, USA": the parts Graph has, in reading order.</summary>
    private static string? FormatAddress(JsonElement a)
    {
        if (a.ValueKind != JsonValueKind.Object) return null;
        var cityLine = string.Join(" ", new[] { Str(a, "state"), Str(a, "postalCode") }.Select(NullIfBlank).OfType<string>());
        var parts = new[] { Str(a, "street"), Str(a, "city"), cityLine, Str(a, "countryOrRegion") }
            .Select(NullIfBlank).OfType<string>().ToList();
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    /// <summary>The JSON for a new contact (<paramref name="original"/> null) or the changed fields of an existing one.</summary>
    internal static Dictionary<string, object?> Body(Contact? original, Contact c)
    {
        var body = new Dictionary<string, object?>();
        void Put(string name, object? value, bool changed) { if (original is null || changed) body[name] = value; }

        Put("displayName", c.DisplayName, original?.DisplayName != c.DisplayName);
        Put("givenName", c.GivenName, original?.GivenName != c.GivenName);
        Put("surname", c.Surname, original?.Surname != c.Surname);
        Put("companyName", c.Company, original?.Company != c.Company);
        Put("jobTitle", c.JobTitle, original?.JobTitle != c.JobTitle);
        Put("personalNotes", c.Notes, original?.Notes != c.Notes);
        Put("birthday", (c.Birthday is { } bd ? bd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T00:00:00Z" : null),
            original?.Birthday != c.Birthday);

        // Graph keeps at most 3 email addresses.
        if (original is null || !original.Emails.SequenceEqual(c.Emails))
            body["emailAddresses"] = c.Emails.Take(3).Select(e => new { name = c.Name, address = e.Value }).ToList();

        if (original is null || !original.Phones.SequenceEqual(c.Phones))
        {
            // Graph has one mobile number and lists of home and work numbers. Unlabeled numbers go to the
            // first free slot: mobile, then home.
            var mobile = c.Phones.FirstOrDefault(p => Is(p, Mobile))?.Value;
            var unlabeled = c.Phones.Where(p => !Is(p, Mobile) && !Is(p, Home) && !Is(p, Work)).Select(p => p.Value).ToList();
            if (mobile is null && unlabeled.Count > 0)
            {
                mobile = unlabeled[0];
                unlabeled.RemoveAt(0);
            }
            body["mobilePhone"] = mobile;
            body["homePhones"] = c.Phones.Where(p => Is(p, Home)).Select(p => p.Value).Concat(unlabeled).ToList();
            body["businessPhones"] = c.Phones.Where(p => Is(p, Work)).Select(p => p.Value).ToList();
        }

        // Postal addresses: only the ones the person changed are sent, as one line in "street".
        foreach (var (field, label) in new[] { ("homeAddress", Home), ("businessAddress", Work), ("otherAddress", Other) })
        {
            var before = original?.Addresses.FirstOrDefault(a => Is(a, label))?.Value;
            var now = c.Addresses.FirstOrDefault(a => Is(a, label))?.Value
                      ?? (label == Home ? c.Addresses.FirstOrDefault(a => !Is(a, Work) && !Is(a, Other) && !Is(a, Home))?.Value : null);
            if (now == before) continue;
            body[field] = now is null
                ? new { street = (string?)null, city = (string?)null, state = (string?)null, postalCode = (string?)null, countryOrRegion = (string?)null }
                : new { street = (string?)now, city = (string?)null, state = (string?)null, postalCode = (string?)null, countryOrRegion = (string?)null };
        }

        return body;
    }

    private static bool Is(LabeledValue v, string label) => string.Equals(v.Label, label, StringComparison.OrdinalIgnoreCase);
}
