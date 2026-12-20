using System.Net;
using System.Text.Json;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Contacts;
using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;
using WinUIMail.Core.Online;
using WinUIMail.Core.Security;
using WinUIMail.Core.Tests.Calendar;
using WinUIMail.Core.Tests.Online;

namespace WinUIMail.Core.Tests.Contacts;

/// <summary>A ContactStore in a fresh temp file, deleted on dispose.</summary>
public sealed class TempContactStore : IAsyncDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("moth-contacts-tests-").FullName;
    public ContactStore Store { get; }

    private TempContactStore() => Store = new ContactStore(Path.Combine(_dir, "contacts.db"));

    public static async Task<TempContactStore> CreateAsync()
    {
        var t = new TempContactStore();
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

/// <summary>An in-memory contacts provider.</summary>
public sealed class FakeContactsApi(AuthMethod method) : IContactsApi
{
    public AuthMethod Method => method;
    public List<Contact> Contacts { get; } = [];
    public List<string> Calls { get; } = [];

    public Task<IReadOnlyList<Contact>> GetContactsAsync(string accessToken, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Contact>>(Contacts.ToList());

    public Task<Contact> CreateAsync(string accessToken, Contact contact, CancellationToken ct = default)
    {
        Calls.Add("create " + contact.Name);
        var made = contact with { RemoteId = "r" + (Contacts.Count + 1), ETag = "e1" };
        Contacts.Add(made);
        return Task.FromResult(made);
    }

    public Task<Contact> UpdateAsync(string accessToken, Contact original, Contact changed, CancellationToken ct = default)
    {
        Calls.Add("update " + original.RemoteId);
        return Task.FromResult(changed with { ETag = "e2" });
    }

    public Task DeleteAsync(string accessToken, Contact contact, CancellationToken ct = default)
    {
        Calls.Add("delete " + contact.RemoteId);
        Contacts.RemoveAll(c => c.RemoteId == contact.RemoteId);
        return Task.CompletedTask;
    }
}

public class ContactModelTests
{
    [Fact]
    public void Name_falls_back_from_display_name_to_parts_to_company_to_address()
    {
        Assert.Equal("Ann B", new Contact { DisplayName = " Ann B " }.Name);
        Assert.Equal("Ann Baker", new Contact { GivenName = "Ann", Surname = "Baker" }.Name);
        Assert.Equal("Acme", new Contact { Company = "Acme" }.Name);
        Assert.Equal("a@b.com", new Contact { Emails = [new("a@b.com")] }.Name);
    }

    [Fact]
    public void Initials_and_sort_key()
    {
        var c = new Contact { GivenName = "Ann", Surname = "Baker", DisplayName = "Ann Baker" };
        Assert.Equal("AB", c.Initials);
        Assert.Equal("Baker Ann", c.SortKey(lastNameFirst: true));
        Assert.Equal("Ann Baker", c.SortKey(lastNameFirst: false));
    }

    [Fact]
    public void Cleaned_drops_blank_entries_and_builds_the_display_name()
    {
        var c = new Contact
        {
            GivenName = " Ann ", Surname = "Baker", Emails = [new(" ann@x.com "), new("  ")], Phones = [new("", "Mobile")],
        }.Cleaned();
        Assert.Equal("Ann Baker", c.DisplayName);
        Assert.Equal([new LabeledValue("ann@x.com")], c.Emails);
        Assert.Empty(c.Phones);
    }

    [Fact]
    public void Matches_name_address_and_phone_digits()
    {
        var c = new Contact { DisplayName = "Ann Baker", Emails = [new("ann@x.com")], Phones = [new("(555) 123-4567")] };
        Assert.True(c.Matches("bak"));
        Assert.True(c.Matches("ann@"));
        Assert.True(c.Matches("5551234"));
        Assert.False(c.Matches("zed"));
    }
}

public class ContactStoreTests
{
    [Fact]
    public async Task Replace_keeps_local_ids_updates_and_removes()
    {
        await using var temp = await TempContactStore.CreateAsync();
        var account = Guid.NewGuid();
        await temp.Store.ReplaceAccountAsync(account,
        [
            new Contact { RemoteId = "a", DisplayName = "Ann", Emails = [new("ann@x.com", "Work")], Birthday = new DateOnly(1990, 5, 1) },
            new Contact { RemoteId = "b", DisplayName = "Bob" },
        ]);
        var first = (await temp.Store.GetContactsAsync(account)).Single(c => c.RemoteId == "a");
        Assert.Equal(new DateOnly(1990, 5, 1), first.Birthday);
        Assert.Equal("Work", first.Emails[0].Label);

        await temp.Store.ReplaceAccountAsync(account, [new Contact { RemoteId = "a", DisplayName = "Ann Baker" }]);
        var after = await temp.Store.GetContactsAsync(account);
        var only = Assert.Single(after);
        Assert.Equal(first.Id, only.Id);
        Assert.Equal("Ann Baker", only.DisplayName);
    }

    [Fact]
    public async Task Local_contacts_save_and_delete()
    {
        await using var temp = await TempContactStore.CreateAsync();
        var saved = await temp.Store.SaveAsync(new Contact { AccountId = Contact.LocalBook, DisplayName = "Me" });
        Assert.True(saved.Id > 0);
        Assert.Single(await temp.Store.GetContactsAsync(Contact.LocalBook));
        Assert.Empty(await temp.Store.GetAccountIdsAsync());
        await temp.Store.DeleteAsync(saved.Id);
        Assert.Empty(await temp.Store.GetContactsAsync());
    }
}

public class ContactsServiceTests
{
    private static readonly MailAccount Outlook = TestAccounts.Create("me@outlook.com") with { Auth = AuthMethod.Microsoft };
    private static readonly MailAccount Gmail = TestAccounts.Create("me@gmail.com") with { Auth = AuthMethod.Google };
    private static readonly MailAccount Imap = TestAccounts.Create("me@example.com");

    private sealed class Rig : IAsyncDisposable
    {
        public required TempContactStore Temp { get; init; }
        public FakeFeatureAccess MsAccess { get; } = new(AuthMethod.Microsoft);
        public FakeFeatureAccess GoogleAccess { get; } = new(AuthMethod.Google);
        public FakeContactsApi MsApi { get; } = new(AuthMethod.Microsoft);
        public FakeContactsApi GoogleApi { get; } = new(AuthMethod.Google);
        public InMemoryCredentialStore Credentials { get; } = new();
        public ContactsService Service => field ??= new ContactsService(Temp.Store, Credentials, [MsAccess, GoogleAccess], [MsApi, GoogleApi]);

        public static async Task<Rig> CreateAsync() => new() { Temp = await TempContactStore.CreateAsync() };
        public ValueTask DisposeAsync() => Temp.DisposeAsync();
    }

    [Fact]
    public async Task Sync_downloads_each_account_and_reports_problems_per_account()
    {
        await using var rig = await Rig.CreateAsync();
        rig.MsApi.Contacts.Add(new Contact { RemoteId = "m1", DisplayName = "Ann", Emails = [new("ann@x.com")] });
        rig.GoogleAccess.Throw = new FeatureAccessRequiredException(OnlineFeature.Contacts, "allow it");
        await rig.Credentials.SetPasswordAsync(Gmail.Id, "google-refresh");

        var results = await rig.Service.SyncAllAsync([Outlook, Gmail, Imap]);

        Assert.Equal([FeatureSyncOutcome.Synced, FeatureSyncOutcome.NeedsAccess, FeatureSyncOutcome.NotSupported],
            results.Select(r => r.Outcome));
        Assert.Single(await rig.Temp.Store.GetContactsAsync(Outlook.Id));
        Assert.Contains((OnlineFeature.Contacts, "google-refresh"), rig.GoogleAccess.Asked);
    }

    [Fact]
    public async Task Connect_stores_the_new_secret_and_syncs()
    {
        await using var rig = await Rig.CreateAsync();
        rig.GoogleAccess.Throw = new FeatureAccessRequiredException(OnlineFeature.Contacts, "allow it");
        rig.GoogleApi.Contacts.Add(new Contact { RemoteId = "people/c1", DisplayName = "Bo" });

        var status = await rig.Service.ConnectAsync(Gmail);

        Assert.Equal(FeatureSyncOutcome.Synced, status.Outcome);
        Assert.Equal("new-refresh-token", await rig.Credentials.GetPasswordAsync(Gmail.Id));
        Assert.Equal([OnlineFeature.Contacts], rig.GoogleAccess.Grants);
    }

    [Fact]
    public async Task Create_update_delete_go_to_the_provider_first()
    {
        await using var rig = await Rig.CreateAsync();
        var made = await rig.Service.CreateAsync(Outlook, new Contact { GivenName = "Ann", Emails = [new("ann@x.com")] });
        Assert.Equal("r1", made.RemoteId);
        Assert.Equal(Outlook.Id, made.AccountId);

        var changed = await rig.Service.UpdateAsync(Outlook, made, made with { Surname = "Baker", DisplayName = "" });
        Assert.Equal("Ann Baker", changed.DisplayName);
        Assert.Equal(made.Id, changed.Id);

        await rig.Service.DeleteAsync(Outlook, changed);
        Assert.Equal(["create Ann", "update r1", "delete r1"], rig.MsApi.Calls);
        Assert.Empty(await rig.Temp.Store.GetContactsAsync());
    }

    [Fact]
    public async Task On_this_PC_contacts_never_go_online_and_empty_ones_are_refused()
    {
        await using var rig = await Rig.CreateAsync();
        var made = await rig.Service.CreateAsync(null, new Contact { DisplayName = "Local Lu", Emails = [new("lu@x.com")] });
        Assert.True(made.IsLocal);
        await rig.Service.UpdateAsync(null, made, made with { Company = "Acme" });
        Assert.Empty(rig.MsApi.Calls);
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CreateAsync(null, new Contact()));

        var book = await rig.Service.GetAddressBookAsync();
        Assert.Equal(new EmailAddress("Local Lu", "lu@x.com"), Assert.Single(book));
        Assert.NotNull(await rig.Service.FindByAddressAsync("LU@x.com"));
    }

    [Fact]
    public async Task Removed_accounts_lose_their_contacts_at_next_sync()
    {
        await using var rig = await Rig.CreateAsync();
        rig.MsApi.Contacts.Add(new Contact { RemoteId = "m1", DisplayName = "Ann" });
        await rig.Service.SyncAllAsync([Outlook]);
        await rig.Service.CreateAsync(null, new Contact { DisplayName = "Keep me" });
        await rig.Service.SyncAllAsync([]);
        Assert.Equal(["Keep me"], (await rig.Temp.Store.GetContactsAsync()).Select(c => c.Name));
    }
}

public class ContactsApiTests
{
    [Fact]
    public async Task Graph_reads_contacts_with_phones_addresses_and_paging()
    {
        var api = new FakeWebApi(uri => uri.Query.Contains("skip")
            ? (HttpStatusCode.OK, new { value = new[] { new { id = "2", displayName = "Bob" } } })
            : (HttpStatusCode.OK, (object)new Dictionary<string, object>
            {
                ["value"] = new object[]
                {
                    new
                    {
                        id = "1", changeKey = "ck", displayName = "Ann Baker", givenName = "Ann", surname = "Baker",
                        emailAddresses = new[] { new { name = "Ann", address = "ann@x.com" } },
                        mobilePhone = "555-1", businessPhones = new[] { "555-2" }, homePhones = Array.Empty<string>(),
                        birthday = "1990-05-01T11:59:00Z",
                        homeAddress = new { street = "1 Main St", city = "Springfield", state = "IL", postalCode = "62701" },
                    },
                },
                ["@odata.nextLink"] = "https://graph.microsoft.com/v1.0/me/contacts?skip=1",
            }));
        var list = await new GraphContactsApi(new HttpClient(api)).GetContactsAsync("t");

        Assert.Equal(2, list.Count);
        var ann = list[0];
        Assert.Equal("ck", ann.ETag);
        Assert.Equal([new LabeledValue("555-1", "Mobile"), new LabeledValue("555-2", "Work")], ann.Phones);
        Assert.Equal("1 Main St, Springfield, IL 62701", Assert.Single(ann.Addresses).Value);
        Assert.Equal(new DateOnly(1990, 5, 1), ann.Birthday);
    }

    [Fact]
    public void Graph_update_sends_only_changed_parts()
    {
        var original = new Contact
        {
            RemoteId = "1", DisplayName = "Ann", Emails = [new("ann@x.com")],
            Addresses = [new("1 Main St, Springfield", "Home")],
        };
        var body = GraphContactsApi.Body(original, original with { JobTitle = "Boss", Phones = [new("555", null)] });

        Assert.Equal(["jobTitle", "mobilePhone", "homePhones", "businessPhones"], body.Keys);
        Assert.Equal("555", body["mobilePhone"]);
    }

    [Fact]
    public void Graph_birthday_is_written_as_midnight_UTC()
    {
        var body = GraphContactsApi.Body(null, new Contact { DisplayName = "Ann", Birthday = new DateOnly(1990, 5, 1) });
        Assert.Equal("1990-05-01T00:00:00Z", body["birthday"]);
    }

    [Fact]
    public async Task Google_reads_people_and_updates_with_a_field_mask_and_etag()
    {
        var api = FakeWebApi.ByRequest(r => r.Method == HttpMethod.Get
            ? (HttpStatusCode.OK, new
            {
                connections = new[]
                {
                    new
                    {
                        resourceName = "people/c1", etag = "et",
                        names = new[] { new { displayName = "Ann Baker", givenName = "Ann", familyName = "Baker" } },
                        emailAddresses = new[] { new { value = "ann@x.com", type = "work", formattedType = "Work" } },
                        birthdays = new[] { new { date = new { month = 5, day = 1 } } },
                    },
                },
            })
            : (HttpStatusCode.OK, new { resourceName = "people/c1", etag = "et2", names = new[] { new { displayName = "Ann B" } } }));
        var google = new GoogleContactsApi(new HttpClient(api));

        var ann = Assert.Single(await google.GetContactsAsync("t"));
        Assert.Equal("people/c1", ann.RemoteId);
        Assert.Equal(new LabeledValue("ann@x.com", "Work"), ann.Emails[0]);
        Assert.Equal(new DateOnly(1, 5, 1), ann.Birthday);

        var updated = await google.UpdateAsync("t", ann, ann with { Notes = "Met at school" });
        Assert.Equal("et2", updated.ETag);
        var patch = api.Requests[^1];
        Assert.Equal(HttpMethod.Patch, patch.Method);
        Assert.Contains("people/c1:updateContact?updatePersonFields=biographies&", patch.RequestUri!.ToString());
        Assert.Equal("et", api.Bodies[^1].GetProperty("etag").GetString());
    }

    [Fact]
    public async Task Forbidden_asks_to_connect_contacts()
    {
        var api = new FakeWebApi(_ => (HttpStatusCode.Forbidden, new { error = new { message = "no" } }));
        var ex = await Assert.ThrowsAsync<FeatureAccessRequiredException>(() => new GoogleContactsApi(new HttpClient(api)).GetContactsAsync("t"));
        Assert.Equal(OnlineFeature.Contacts, ex.Feature);
        Assert.Contains("Connect contacts", ex.Message);
    }
}

public class AddressBookSuggestionTests
{
    [Fact]
    public void Saved_contacts_rank_first_use_their_saved_name_and_skip_the_automated_filter()
    {
        var now = DateTimeOffset.Parse("2026-12-20T00:00Z");
        var sightings = new[]
        {
            new ContactSighting(new EmailAddress("Annie", "ann@x.com"), now, Sent: false),
            new ContactSighting(new EmailAddress("Andy", "andy@x.com"), now, Sent: true),
        };
        var s = new ContactSuggestions(sightings, now, addressBook: [new EmailAddress("Ann Baker", "ann@x.com"), new("Alerts", "alerts@bank.com")]);
        var result = s.Suggest("a");
        Assert.Equal("Ann Baker", result[0].Name);
        Assert.Contains(result, a => a.Address == "alerts@bank.com");
    }
}
