using System.Globalization;
using WinUIMail.Core.Model;

namespace WinUIMail.Core.Contacts;

/// <summary>
/// One person on the People page: their contact, or several when the same person is saved in more than one address
/// book. The contacts stay separate where they are saved; only the page shows them together.
/// </summary>
public sealed class Person
{
    public Person(IReadOnlyList<Contact> contacts)
    {
        if (contacts.Count == 0) throw new ArgumentException("A person needs at least one contact.", nameof(contacts));
        Contacts = contacts;
        Main = contacts.FirstOrDefault(c => c.HasOwnName) ?? contacts[0];
        Emails = Join(c => c.Emails, v => v.Trim().ToUpperInvariant());
        Phones = Join(c => c.Phones, PhoneKey);
        Addresses = Join(c => c.Addresses, v => string.Join(' ', v.ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
        var notes = contacts.Select(c => c.Notes?.Trim()).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList();
        Notes = notes.Count == 0 ? null : string.Join("\n\n", notes);
    }

    /// <summary>Someone seen in mail who isn't saved.</summary>
    public static Person Unsaved(EmailAddress address) => new([Contact.FromAddress(address)]);

    public IReadOnlyList<Contact> Contacts { get; }

    /// <summary>The contact the name comes from.</summary>
    public Contact Main { get; }

    public string Name => Main.Name;
    public bool IsSaved => Main.Id != 0;
    public bool IsFavorite => Contacts.Any(c => c.IsFavorite);
    public string? Company => First(c => c.Company);
    public string? JobTitle => First(c => c.JobTitle);
    public string? Notes { get; }

    /// <summary>The birthday, preferring one with a year.</summary>
    public DateOnly? Birthday => Contacts.Select(c => c.Birthday).Where(b => b is not null).OrderBy(b => b!.Value.Year == 1).FirstOrDefault();

    public IReadOnlyList<LabeledValue> Emails { get; }
    public IReadOnlyList<LabeledValue> Phones { get; }
    public IReadOnlyList<LabeledValue> Addresses { get; }

    public bool Matches(string text) => Contacts.Any(c => c.Matches(text));

    public bool HasAddress(string address) =>
        Emails.Any(e => string.Equals(e.Value.Trim(), address.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The heading the person is listed under: a letter without its accent where the language allows, or "#".</summary>
    public string Heading(bool lastNameFirst)
    {
        var key = Main.SortKey(lastNameFirst).TrimStart();
        if (key.Length == 0 || !char.IsLetter(key[0])) return "#";
        var letter = key[..1].ToUpper(CultureInfo.CurrentCulture);
        var plain = letter.Normalize(System.Text.NormalizationForm.FormD)[..1];
        // É belongs under E in English, but Å is a letter of its own in Swedish.
        return CultureInfo.CurrentCulture.CompareInfo.Compare(letter, plain, CompareOptions.IgnoreNonSpace) == 0 ? plain : letter;
    }

    /// <summary>
    /// Groups contacts that are the same person. Two contacts are put together when they have the same name and share an
    /// email address or phone number, or when they are the only one with that full name in different address books.
    /// A contact without a name joins whoever has its address. People who only share an address (a family, an office)
    /// stay apart.
    /// </summary>
    public static IReadOnlyList<Person> Group(IEnumerable<Contact> contacts)
    {
        var groups = new List<List<Contact>>();
        var all = contacts.ToList();
        foreach (var sameName in all.Where(c => c.HasOwnName).GroupBy(c => NameKey(c.Name)))
        {
            var fullName = sameName.Key.Contains(' ');
            var onePerBook = sameName.GroupBy(c => c.AccountId).All(b => b.Count() == 1);
            if (fullName && onePerBook)
            {
                groups.Add([.. sameName]);
                continue;
            }

            var parts = new List<List<Contact>>();
            foreach (var c in sameName)
            {
                var hits = parts.Where(p => p.Any(o => SharesDetail(o, c))).ToList();
                var joined = hits.SelectMany(h => h).Append(c).ToList();
                parts.RemoveAll(hits.Contains);
                parts.Add(joined);
            }
            groups.AddRange(parts);
        }

        // Looked up by address and number: some address books have thousands of contacts without a name.
        var byDetail = new Dictionary<string, List<Contact>>();
        foreach (var g in groups)
            foreach (var key in g.SelectMany(DetailKeys)) byDetail.TryAdd(key, g);
        foreach (var c in all.Where(c => !c.HasOwnName))
        {
            var keys = DetailKeys(c).ToList();
            var home = keys.Select(k => byDetail.GetValueOrDefault(k)).FirstOrDefault(g => g is not null);
            if (home is null) groups.Add(home = []);
            home.Add(c);
            foreach (var key in keys) byDetail.TryAdd(key, home);
        }

        return groups.Select(g => new Person(g)).ToList();
    }

    private static bool SharesDetail(Contact a, Contact b) => DetailKeys(a).Intersect(DetailKeys(b)).Any();

    /// <summary>The contact's email addresses, and phone numbers long enough to be one person's, in a form that compares.</summary>
    private static IEnumerable<string> DetailKeys(Contact c) =>
        c.Emails.Select(e => e.Value.Trim().ToUpperInvariant()).Where(v => v.Length > 0)
            .Concat(c.Phones.Select(p => PhoneKey(p.Value)).Where(k => k.Length >= 7));

    private static string NameKey(string name) =>
        string.Join(' ', name.ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string PhoneKey(string phone)
    {
        var digits = new string(phone.Where(char.IsDigit).ToArray());
        return digits.Length == 0 ? phone.Trim() : digits;
    }

    private string? First(Func<Contact, string?> pick) =>
        Contacts.OrderByDescending(c => ReferenceEquals(c, Main)).Select(pick).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    private IReadOnlyList<LabeledValue> Join(Func<Contact, IEnumerable<LabeledValue>> pick, Func<string, string> key) =>
        Contacts.SelectMany(pick).GroupBy(v => key(v.Value)).Select(g => g.FirstOrDefault(v => v.Label is not null) ?? g.First()).ToList();
}
