using System.Globalization;
using WinUIMail.Core.Appearance;
using WinUIMail.Core.Contacts;
using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;

namespace WinUIMail.Core.Tests.Contacts;

public class PeopleTests
{
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();
    private static long _id;

    private static Contact C(Guid book, string name, string? email = null, string? phone = null) => new()
    {
        Id = ++_id,
        AccountId = book,
        DisplayName = name,
        Emails = email is null ? [] : [new LabeledValue(email)],
        Phones = phone is null ? [] : [new LabeledValue(phone)],
    };

    [Fact]
    public void Same_full_name_in_two_books_is_one_person_with_everything_joined()
    {
        var p = Assert.Single(Person.Group([
            C(A, "Ann Baker", "ann@work.com", "+1 555 0100") with { Company = "Contoso", Notes = "One" },
            C(B, "ann  baker", "ANN@home.com", "1 (555) 0100") with { JobTitle = "Chef", Notes = "Two" }]));
        Assert.Equal(["ann@work.com", "ANN@home.com"], p.Emails.Select(e => e.Value));
        Assert.Single(p.Phones);
        Assert.Equal(("Contoso", "Chef", "One\n\nTwo"), (p.Company, p.JobTitle, p.Notes));
    }

    [Fact]
    public void Same_name_twice_in_one_book_stays_two_people_unless_they_share_a_detail()
    {
        Assert.Equal(2, Person.Group([C(A, "John Smith", "j1@x.com"), C(A, "John Smith", "j2@x.com")]).Count);
        Assert.Single(Person.Group([C(A, "John Smith", "j1@x.com"), C(A, "John Smith", "J1@x.com")]));
        Assert.Equal(3, Person.Group([C(A, "John Smith", "j1@x.com"), C(A, "John Smith", "j2@x.com"), C(B, "John Smith", "j3@x.com")]).Count);
    }

    [Fact]
    public void People_sharing_only_an_address_stay_apart_and_first_names_need_a_shared_detail()
    {
        Assert.Equal(2, Person.Group([C(A, "Ann Baker", "home@x.com"), C(B, "Bob Baker", "home@x.com")]).Count);
        Assert.Equal(2, Person.Group([C(A, "Ann", "a@x.com"), C(B, "Ann", "b@x.com")]).Count);
        Assert.Single(Person.Group([C(A, "Ann", "a@x.com"), C(B, "Ann", "a@x.com")]));
    }

    [Fact]
    public void A_contact_without_a_name_joins_whoever_has_its_address()
    {
        var p = Assert.Single(Person.Group([C(A, "", "ann@x.com"), C(B, "Ann Baker", "ann@x.com")]));
        Assert.Equal("Ann Baker", p.Name);
        Assert.Single(p.Emails);
    }

    [Fact]
    public void A_big_address_book_is_grouped_quickly()
    {
        var contacts = Enumerable.Range(0, 6000).SelectMany(i => new[]
        {
            C(A, $"Person{i} Name{i}", $"p{i}@x.com", $"555{i:0000000}"), C(B, "", $"p{i}@x.com"), C(B, "", $"n{i}@x.com"),
        }).ToList();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(12000, Person.Group(contacts).Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"took {watch.Elapsed}");
    }

    [Fact]
    public void Birthday_with_a_year_wins()
    {
        var p = new Person([C(A, "Ann Baker") with { Birthday = new DateOnly(1, 5, 4) }, C(B, "Ann Baker") with { Birthday = new DateOnly(1990, 5, 4) }]);
        Assert.Equal(1990, p.Birthday!.Value.Year);
        Assert.Null(new Person([C(A, "Ann Baker")]).Birthday);
    }

    [Theory]
    [InlineData("en-US", "Émile Roy", "E")]
    [InlineData("sv-SE", "Åsa Berg", "Å")]
    [InlineData("en-US", "zoe", "Z")]
    [InlineData("en-US", "3M", "#")]
    public void Headings_follow_the_language(string culture, string name, string heading)
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo(culture);
        try { Assert.Equal(heading, new Person([C(A, name)]).Heading(false)); }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Theory]
    [InlineData("Ben Carter", "Ben", "Carter", "Ben Carter")]
    [InlineData("Carter, Ben", "Ben", "Carter", "Ben Carter")]
    [InlineData("'Ben Carter'", "Ben", "Carter", "Ben Carter")]
    [InlineData("O'Brien & Co", null, null, "O'Brien & Co")]
    [InlineData("ben@x.com", null, null, "ben@x.com")]
    [InlineData(null, null, null, "ben@x.com")]
    public void A_sender_becomes_an_unsaved_person(string? name, string? given, string? surname, string shown)
    {
        var p = Person.Unsaved(new EmailAddress(name, "ben@x.com"));
        Assert.False(p.IsSaved);
        Assert.Equal((given, surname, shown), (p.Main.GivenName, p.Main.Surname, p.Name));
        Assert.True(p.HasAddress("BEN@x.com"));
    }

    [Fact]
    public void Frequent_people_are_ones_you_write_to_and_never_automated()
    {
        var now = DateTimeOffset.UtcNow;
        IEnumerable<ContactSighting> Seen(string address, int received, int sent, int daysAgo = 0) =>
            Enumerable.Range(0, received + sent).Select(i => new ContactSighting(new EmailAddress("N", address), now.AddDays(-daysAgo), i < sent));

        var found = FrequentPeople.Find(
        [
            .. Seen("ann@x.com", 2, 1), .. Seen("bob@x.com", 0, 5), .. Seen("shop@x.com", 50, 0), .. Seen("rare@x.com", 1, 1),
            .. Seen("noreply@x.com", 5, 5), .. Seen("reply+abc@x.com", 5, 5), .. Seen("me@x.com", 9, 9), .. Seen("old@x.com", 0, 6, 3650),
        ], now, ["ME@x.com"]);
        Assert.Equal(["bob@x.com", "ann@x.com", "old@x.com"], found.Select(f => f.Address));
    }

    [Fact]
    public void Next_birthday_handles_today_next_year_and_leap_days()
    {
        var today = new DateOnly(2026, 12, 21);
        Assert.Equal(today, PeopleDates.NextBirthday(new DateOnly(1990, 12, 21), today));
        Assert.Equal(new DateOnly(2027, 1, 2), PeopleDates.NextBirthday(new DateOnly(1, 1, 2), today));
        Assert.Equal(new DateOnly(2027, 2, 28), PeopleDates.NextBirthday(new DateOnly(2000, 2, 29), today));
        Assert.Equal(new DateOnly(2028, 2, 29), PeopleDates.NextBirthday(new DateOnly(2000, 2, 29), new DateOnly(2028, 1, 1)));
    }

    [Theory]
    [InlineData(0, "today")]
    [InlineData(-1, "today")]
    [InlineData(1, "yesterday")]
    [InlineData(13, "13 days ago")]
    [InlineData(14, "2 weeks ago")]
    [InlineData(60, "2 months ago")]
    [InlineData(400, "a year ago")]
    [InlineData(800, "2 years ago")]
    public void Ago_reads_naturally(int days, string text)
    {
        var today = new DateOnly(2026, 12, 21);
        Assert.Equal(text, PeopleDates.Ago(today.AddDays(-days), today));
    }

    [Fact]
    public void Person_colors_are_stable_and_white_text_reads_on_them()
    {
        Assert.Equal(PersonColors.For("Ann Baker"), PersonColors.For(" ann baker "));
        Assert.True(new[] { "Ann", "Ben", "Cho", "Dev", "Eve", "Fay", "Gus", "Hal" }.Select(PersonColors.For).Distinct().Count() >= 4);
        static double L(byte v) { var c = v / 255.0; return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
        foreach (var hex in PersonColors.Palette)
        {
            var c = new AccountColor("", hex);
            var contrast = 1.05 / (0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B) + 0.05);
            Assert.True(contrast >= 4.5, $"{hex}: {contrast:0.00}");
        }
    }

    [Fact]
    public async Task Favorites_survive_a_sync_and_an_edit()
    {
        await using var t = await TempContactStore.CreateAsync();
        var remote = new Contact { RemoteId = "r1", DisplayName = "Ann" };
        await t.Store.ReplaceAccountAsync(A, [remote]);
        var saved = Assert.Single(await t.Store.GetContactsAsync());
        Assert.False(saved.IsFavorite);

        await t.Store.SetFavoriteAsync([saved.Id], true);
        await t.Store.ReplaceAccountAsync(A, [remote with { DisplayName = "Ann Baker" }]);
        await t.Store.SaveAsync(saved with { Company = "Contoso" });
        Assert.True(Assert.Single(await t.Store.GetContactsAsync()).IsFavorite);

        await t.Store.SetFavoriteAsync([saved.Id], false);
        Assert.False((await t.Store.GetContactAsync(saved.Id))!.IsFavorite);
    }
}
