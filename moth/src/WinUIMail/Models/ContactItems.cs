using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Contacts;
using WinUIMail.Core.Model;
using WinUIMail.Core.Online;

namespace WinUIMail.Models;

/// <summary>One of the address books a person is saved in, with that account's color.</summary>
public sealed record PersonBook(Contact Contact, string Label, SolidColorBrush Brush);

/// <summary>One person in the People list, or someone from mail who isn't saved (then <paramref name="books"/> is empty).</summary>
public sealed class ContactItem(Person person, IReadOnlyList<PersonBook> books, bool showBooks = false)
{
    private static readonly Dictionary<string, SolidColorBrush> Pictures = [];

    public Person Person { get; } = person;
    public string Name => Person.Name;
    public string Initials => Person.Main.Initials;

    /// <summary>The round picture's color, always the same for the same name.</summary>
    public SolidColorBrush PictureBrush
    {
        get
        {
            var hex = PersonColors.For(Name);
            if (!Pictures.TryGetValue(hex, out var brush)) Pictures[hex] = brush = AccountBrushes.For(hex);
            return brush;
        }
    }

    /// <summary>The second line: first email address, else the company, else the first phone number.</summary>
    public string Subtitle => FirstOther(Person.Emails.FirstOrDefault()?.Value, Person.Company, Person.Phones.FirstOrDefault()?.Value);

    private string FirstOther(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrEmpty(v) && v != Name) ?? "";

    /// <summary>The address books the person is in.</summary>
    public IReadOnlyList<PersonBook> Books { get; } = books;

    /// <summary>The color dots in the list; none when there is only one address book.</summary>
    public IReadOnlyList<PersonBook> Dots { get; } = showBooks ? books : [];

    public bool IsSaved => Person.IsSaved;
    public bool IsUnsaved => !Person.IsSaved;
    public string BookText => Books.Count == 0
        ? "Not in your contacts"
        : "Saved " + string.Join(" and ", Books.Select(b => b.Contact.IsLocal ? "on this PC" : $"in {b.Label}").Distinct());

    public string? JobLine => (Person.JobTitle, Person.Company) switch
    {
        (null, null) => null,
        ({ } t, null) => t,
        (null, { } c) => c == Name ? null : c,
        ({ } t, { } c) => $"{t}, {c}",
    };

    public bool HasJobLine => JobLine is not null;
    public bool HasEmail => Person.Emails.Any(e => e.Value.Contains('@'));
    public bool HasPhone => Person.Phones.Count > 0;
    public bool HasNotes => Person.Notes is not null;
    public string Notes => Person.Notes ?? "";

    public string FavoriteGlyph => Person.IsFavorite ? "\uE735" : "\uE734";
    public string FavoriteTip => Person.IsFavorite ? "Remove from favorites" : "Add to favorites";

    /// <summary>The rows of the contact card: addresses, phone numbers and birthday.</summary>
    public IReadOnlyList<PersonDetail> Details { get; } = ListDetails(person);

    public bool HasDetails => Details.Count > 0;

    private static List<PersonDetail> ListDetails(Person person)
    {
        var list = new List<PersonDetail>();
        list.AddRange(person.Emails.Select(v => new PersonDetail(PersonDetailKind.Email, v.Value, v.Label ?? "Email")));
        list.AddRange(person.Phones.Select(v => new PersonDetail(PersonDetailKind.Phone, v.Value, v.Label ?? "Phone")));
        list.AddRange(person.Addresses.Select(v => new PersonDetail(PersonDetailKind.Address, v.Value, v.Label ?? "Address")));
        if (person.Birthday is { } b)
            list.Add(new PersonDetail(PersonDetailKind.Birthday, b.Year > 1 ? b.ToString("D") : b.ToString("M"), "Birthday"));
        return list;
    }

    /// <summary>True if this is the same person as <paramref name="other"/>, which may have been read before a change.</summary>
    public bool IsSameAs(ContactItem other) => other.IsSaved
        ? Person.Contacts.Any(c => other.Person.Contacts.Any(o => o.Id == c.Id))
        : other.Person.Emails.Any(e => Person.HasAddress(e.Value));

    /// <summary>What a screen reader says for the row.</summary>
    public override string ToString() => Subtitle.Length == 0 ? Name : $"{Name}, {Subtitle}";
}

public enum PersonDetailKind { Email, Phone, Address, Birthday }

/// <summary>A row of a person's contact card, with what its button does.</summary>
public sealed record PersonDetail(PersonDetailKind Kind, string Value, string Label)
{
    public string Glyph => Kind switch
    {
        PersonDetailKind.Email => "\uE715",
        PersonDetailKind.Phone => "\uE717",
        PersonDetailKind.Address => "\uE707",
        _ => "\uE787",
    };

    public string Action => Kind switch
    {
        PersonDetailKind.Email => "Email",
        PersonDetailKind.Phone => "Call",
        PersonDetailKind.Address => "Open map",
        _ => "",
    };

    public bool HasAction => Action.Length > 0;
    public string ActionName => $"{Action} {Value}";
    public string CopyName => $"Copy {Value}";
}

/// <summary>A heading in the People list with the people under it.</summary>
public sealed partial class PeopleGroup(string title, IEnumerable<ContactItem> people) : List<ContactItem>(people)
{
    public string Title { get; } = title;
}

/// <summary>A choice in the People page's account filter; no <paramref name="AccountId"/> means everyone.</summary>
public sealed record BookFilter(Guid? AccountId, string Label, SolidColorBrush? Brush)
{
    public bool HasBrush => Brush is not null;
    public override string ToString() => Label;
}

/// <summary>A birthday coming up.</summary>
public sealed class BirthdayItem(ContactItem person, DateOnly day, DateOnly today)
{
    public ContactItem Person { get; } = person;
    public string Name => Person.Name;

    /// <summary>What a screen reader says for the row: the name, then when.</summary>
    public string Spoken => $"{Name}, {When}";

    public string When
    {
        get
        {
            var when = PeopleDates.When(day, today);
            return Person.Person.Birthday is { Year: > 1 } b && day.Year > b.Year ? $"{when}, turns {day.Year - b.Year}" : when;
        }
    }
}

/// <summary>An address book new contacts can go in: an account's contacts, or On this PC (AccountId null).</summary>
public sealed record ContactBookChoice(Guid? AccountId, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A message in a contact's "Recent mail" list.</summary>
public sealed class RecentMailItem(MessageSummary message)
{
    public MessageSummary Message { get; } = message;
    public long Id => Message.Id;
    public string Subject => string.IsNullOrWhiteSpace(Message.Subject) ? "(No subject)" : Message.Subject;
    public string From => Message.From?.Name ?? Message.From?.Address ?? "";
    public string DateText => Message.Date.LocalDateTime.Date == DateTime.Today
        ? Message.Date.LocalDateTime.ToString("t")
        : Message.Date.LocalDateTime.ToString("d");
}

/// <summary>
/// An account's contacts (or tasks) sync state, shown as a bar at the top of the page when it needs attention.
/// </summary>
public sealed class FeatureAccountItem(MailAccount account, FeatureAccountStatus status, OnlineFeature feature)
{
    public MailAccount Account { get; } = account;
    public FeatureAccountStatus Status { get; } = status;
    public OnlineFeature Feature { get; } = feature;
    public string Email => Account.EmailAddress;

    public bool NeedsAccess => Status.Outcome == FeatureSyncOutcome.NeedsAccess;

    public bool HasProblem => Status.Outcome is FeatureSyncOutcome.NeedsAccess or FeatureSyncOutcome.NeedsSignIn or FeatureSyncOutcome.Failed;

    public string ProblemTitle => Status.Outcome switch
    {
        FeatureSyncOutcome.NeedsAccess => $"Connect the {OnlineFeatures.Noun(Feature)} of {Email}",
        FeatureSyncOutcome.NeedsSignIn => $"Sign in to {Email} again",
        _ => $"Couldn't update the {OnlineFeatures.Noun(Feature)} of {Email}",
    };

    public string ProblemMessage => Status.Outcome == FeatureSyncOutcome.NeedsAccess
        ? $"Moth needs your permission once to show this account's {OnlineFeatures.Noun(Feature)}."
        : Status.Message ?? "";

    public string ConnectLabel => OnlineFeatures.ConnectLabel(Feature);

    public InfoBarSeverity Severity => NeedsAccess ? InfoBarSeverity.Informational : InfoBarSeverity.Warning;
}
