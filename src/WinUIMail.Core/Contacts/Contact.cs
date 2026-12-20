using WinUIMail.Core.Model;

namespace WinUIMail.Core.Contacts;

/// <summary>An email address, phone number or postal address with an optional label such as "Work" or "Mobile".</summary>
public sealed record LabeledValue(string Value, string? Label = null);

/// <summary>
/// One person in an address book. <see cref="AccountId"/> says which: a Microsoft or Google account's contacts,
/// or <see cref="Guid.Empty"/> for the "On this PC" address book (people saved only in Moth).
/// </summary>
public sealed record Contact
{
    /// <summary>The "On this PC" address book.</summary>
    public static readonly Guid LocalBook = Guid.Empty;

    /// <summary>Moth's own number for the contact (0 for one not saved yet).</summary>
    public long Id { get; init; }

    public Guid AccountId { get; init; }

    /// <summary>The provider's id: a Graph contact id or a Google resource name (people/c123). Null on this PC.</summary>
    public string? RemoteId { get; init; }

    /// <summary>The provider's version tag (Graph changeKey, Google etag). Google needs it to change the contact.</summary>
    public string? ETag { get; init; }

    public string DisplayName { get; init; } = "";
    public string? GivenName { get; init; }
    public string? Surname { get; init; }
    public string? Company { get; init; }
    public string? JobTitle { get; init; }
    public DateOnly? Birthday { get; init; }
    public string? Notes { get; init; }
    public IReadOnlyList<LabeledValue> Emails { get; init; } = [];
    public IReadOnlyList<LabeledValue> Phones { get; init; } = [];
    public IReadOnlyList<LabeledValue> Addresses { get; init; } = [];

    public bool IsLocal => AccountId == LocalBook;

    /// <summary>What to show: the display name, else first and last name, else the company, else the first address.</summary>
    public string Name
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(DisplayName)) return DisplayName.Trim();
            var full = $"{GivenName} {Surname}".Trim();
            if (full.Length > 0) return full;
            if (!string.IsNullOrWhiteSpace(Company)) return Company.Trim();
            return Emails.FirstOrDefault()?.Value ?? Phones.FirstOrDefault()?.Value ?? "(No name)";
        }
    }

    /// <summary>The key the list is sorted by: first name first, or last name first.</summary>
    public string SortKey(bool lastNameFirst)
    {
        if (lastNameFirst && !string.IsNullOrWhiteSpace(Surname))
            return $"{Surname} {GivenName}".Trim();
        return Name;
    }

    /// <summary>Up to two letters for the round picture: "AB" for Ann Baker.</summary>
    public string Initials
    {
        get
        {
            var words = Name.Split([' ', '.', ',', '-', '@'], StringSplitOptions.RemoveEmptyEntries)
                .Where(w => char.IsLetterOrDigit(w[0])).ToList();
            return words.Count switch
            {
                0 => "?",
                1 => words[0][..1].ToUpperInvariant(),
                _ => (words[0][..1] + words[^1][..1]).ToUpperInvariant(),
            };
        }
    }

    /// <summary>The contact's email addresses as To-box addresses, with the contact's name.</summary>
    public IEnumerable<EmailAddress> MailAddresses =>
        Emails.Where(e => e.Value.Contains('@')).Select(e => new EmailAddress(Name, e.Value.Trim()));

    /// <summary>
    /// The same contact with blank entries removed and text trimmed, ready to save. The display name is made from
    /// the first and last name when it is empty.
    /// </summary>
    public Contact Cleaned()
    {
        static string? T(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        static IReadOnlyList<LabeledValue> L(IEnumerable<LabeledValue> list) =>
            list.Where(v => !string.IsNullOrWhiteSpace(v.Value)).Select(v => new LabeledValue(v.Value.Trim(), T(v.Label))).ToList();
        var given = T(GivenName);
        var sur = T(Surname);
        var display = T(DisplayName) ?? T($"{given} {sur}") ?? "";
        return this with
        {
            DisplayName = display,
            GivenName = given,
            Surname = sur,
            Company = T(Company),
            JobTitle = T(JobTitle),
            Notes = T(Notes),
            Emails = L(Emails),
            Phones = L(Phones),
            Addresses = L(Addresses),
        };
    }

    /// <summary>True if the person typed nothing worth saving.</summary>
    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(DisplayName) && string.IsNullOrWhiteSpace(GivenName) && string.IsNullOrWhiteSpace(Surname) &&
        string.IsNullOrWhiteSpace(Company) && Emails.All(e => string.IsNullOrWhiteSpace(e.Value)) &&
        Phones.All(p => string.IsNullOrWhiteSpace(p.Value));

    /// <summary>True if <paramref name="text"/> is in the name, company, an email address or a phone number.</summary>
    public bool Matches(string text)
    {
        var t = text.Trim();
        if (t.Length == 0) return true;
        bool In(string? s) => s is not null && s.Contains(t, StringComparison.CurrentCultureIgnoreCase);
        if (In(Name) || In(GivenName) || In(Surname) || In(Company) || In(JobTitle)) return true;
        if (Emails.Any(e => In(e.Value))) return true;
        var digits = new string(t.Where(char.IsDigit).ToArray());
        return digits.Length >= 3 && Phones.Any(p => new string(p.Value.Where(char.IsDigit).ToArray()).Contains(digits));
    }
}
