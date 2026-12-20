using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Contacts;
using WinUIMail.Core.Model;
using WinUIMail.Core.Online;

namespace WinUIMail.Models;

/// <summary>One person in the People list.</summary>
public sealed class ContactItem(Contact contact, string bookLabel)
{
    public Contact Contact { get; } = contact;
    public long Id => Contact.Id;
    public string Name => Contact.Name;
    public string Initials => Contact.Initials;

    /// <summary>The second line: first email address, else the company, else the first phone number.</summary>
    public string Subtitle => Contact.Emails.FirstOrDefault()?.Value ?? Contact.Company ?? Contact.Phones.FirstOrDefault()?.Value ?? "";

    /// <summary>Which address book it's in: an account's address, or "On this PC".</summary>
    public string BookLabel { get; } = bookLabel;

    public string? JobLine => (Contact.JobTitle, Contact.Company) switch
    {
        (null, null) => null,
        ({ } t, null) => t,
        (null, { } c) => c,
        ({ } t, { } c) => $"{t}, {c}",
    };

    public bool HasJobLine => JobLine is not null;

    public string? BirthdayText => Contact.Birthday is { } b
        ? b.Year > 1 ? b.ToString("D") : b.ToString("M")
        : null;

    public bool HasEmail => Contact.Emails.Count > 0;
    public bool HasPhones => Contact.Phones.Count > 0;
    public bool HasAddresses => Contact.Addresses.Count > 0;
    public bool HasBirthday => BirthdayText is not null;
    public bool HasNotes => Contact.Notes is not null;
    public string Notes => Contact.Notes ?? "";
    public IReadOnlyList<LabeledValue> Emails => Contact.Emails;
    public IReadOnlyList<LabeledValue> Phones => Contact.Phones;
    public IReadOnlyList<LabeledValue> Addresses => Contact.Addresses;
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
