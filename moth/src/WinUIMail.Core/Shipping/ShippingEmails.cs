using System.Net;
using System.Text.RegularExpressions;
using WinUIMail.Core.Model;

namespace WinUIMail.Core.Shipping;

/// <summary>Where a package is, as far as its emails say.</summary>
public enum PackageStatus
{
    /// <summary>No email has said yet.</summary>
    Unknown = 0,
    LabelCreated = 1,
    InTransit = 2,
    OutForDelivery = 3,
    Delivered = 4,
    /// <summary>Delayed, a missed delivery, returned, or another snag.</summary>
    Problem = 5,
}

/// <summary>Reads shipping emails: whether an email is about a shipment, and what it says happened.</summary>
public static partial class ShippingEmails
{
    /// <summary>
    /// True if the subject or sender suggests a shipping email. Only these emails are downloaded
    /// and searched for tracking numbers, so this errs on the side of yes.
    /// </summary>
    public static bool LooksLikeShipping(string? subject, EmailAddress? from) =>
        (subject is not null && ShippingSubject().IsMatch(subject)) ||
        (from?.Address is { } address && ShippingSender().IsMatch(address));

    /// <summary>True if the email's text talks about tracking a shipment.</summary>
    public static bool MentionsTracking(string? text) => text is not null && TrackingWords().IsMatch(text);

    /// <summary>
    /// What the email says happened to the package. The subject wins over the text. The text is read
    /// strictly (whole phrases such as "is out for delivery"), because shipping emails carry progress
    /// bars ("Ordered, Shipped, Out for delivery, Delivered") and general notes ("deliveries may be delayed").
    /// </summary>
    public static PackageStatus ReadStatus(string? subject, string? text)
    {
        var fromSubject = StatusIn(subject, SubjectRules);
        if (fromSubject != PackageStatus.Unknown) return fromSubject;
        // The top of the email says what happened; footers are full of general delivery wording.
        return StatusIn(text is { Length: > 3000 } ? text[..3000] : text, BodyRules);
    }

    /// <summary>A short label for a status, such as "Out for delivery".</summary>
    public static string Describe(PackageStatus status) => status switch
    {
        PackageStatus.LabelCreated => "Label created",
        PackageStatus.InTransit => "On the way",
        PackageStatus.OutForDelivery => "Out for delivery",
        PackageStatus.Delivered => "Delivered",
        PackageStatus.Problem => "Needs attention",
        _ => "Waiting for news",
    };

    private static PackageStatus StatusIn(string? s, (PackageStatus Status, Regex Rule)[] rules)
    {
        if (string.IsNullOrWhiteSpace(s)) return PackageStatus.Unknown;
        foreach (var (status, rule) in rules)
            if (rule.IsMatch(s)) return status;
        return PackageStatus.Unknown;
    }

    // Checked in this order: the first that matches wins.
    private static readonly (PackageStatus, Regex)[] SubjectRules =
    [
        (PackageStatus.Delivered, SubjectDelivered()),
        (PackageStatus.OutForDelivery, SubjectOutForDelivery()),
        (PackageStatus.Problem, SubjectProblem()),
        (PackageStatus.InTransit, SubjectInTransit()),
        (PackageStatus.LabelCreated, LabelCreated()),
    ];

    private static readonly (PackageStatus, Regex)[] BodyRules =
    [
        (PackageStatus.Delivered, BodyDelivered()),
        (PackageStatus.OutForDelivery, BodyOutForDelivery()),
        (PackageStatus.Problem, BodyProblem()),
        (PackageStatus.InTransit, BodyInTransit()),
        (PackageStatus.LabelCreated, LabelCreated()),
    ];

    /// <summary>Plain text of an email body: the text part, or the HTML with its tags taken out.</summary>
    public static string BodyText(MessageBody body)
    {
        if (!string.IsNullOrWhiteSpace(body.TextBody)) return body.TextBody;
        if (string.IsNullOrWhiteSpace(body.HtmlBody)) return string.Empty;
        var noHidden = HiddenBlocks().Replace(body.HtmlBody, " ");
        return WebUtility.HtmlDecode(Tags().Replace(noHidden, " "));
    }

    /// <summary>Every link address in the HTML body.</summary>
    public static IEnumerable<string> Links(MessageBody body)
    {
        if (!string.IsNullOrEmpty(body.HtmlBody))
            foreach (Match m in Href().Matches(body.HtmlBody))
                yield return WebUtility.HtmlDecode(m.Groups[1].Value);
        if (!string.IsNullOrEmpty(body.TextBody))
            foreach (Match m in PlainUrl().Matches(body.TextBody))
                yield return m.Value;
    }

    private const RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(
        @"\b(ship(ped|ping|ment|s)|track(ing)?|deliver(y|ed|ing)|out for delivery|on (its|the|their) way|in transit|" +
        @"package|parcel|arriv(ing|ed|es|al)|dispatched|label created|picked up)\b", Opts)]
    private static partial Regex ShippingSubject();

    [GeneratedRegex(@"@([a-z0-9-]+\.)*(ups|fedex|usps|dhl|amazon|shipment-tracking|narvar|aftership|shopify|shipstation|route|ordertracking)\.", Opts)]
    private static partial Regex ShippingSender();

    [GeneratedRegex(@"\b(tracking (number|no\.?|#|id|code)|track (your|my|this) (package|order|shipment|parcel|delivery))", Opts)]
    private static partial Regex TrackingWords();

    // ---- subject rules (short, so single words are safe)

    [GeneratedRegex(@"(^\s*delivered\b|\bdelivered\s*[:!.]?\s*$|\bdelivered:|(?<!not |n't |never )\b(has been|have been|was|were|got|is now) delivered\b)", Opts)]
    private static partial Regex SubjectDelivered();

    [GeneratedRegex(@"\b(out for delivery|arriving today|(scheduled for )?delivery today|will be delivered today)\b", Opts)]
    private static partial Regex SubjectOutForDelivery();

    [GeneratedRegex(
        @"\b(delivery (exception|attempt(ed)?|failed|was attempted|delayed)|exception|delayed|running late|unable to deliver|" +
        @"(could not|couldn't|cannot|can't) (be )?deliver(ed)?|missed (your )?delivery|return(ed|ing) to sender|held at|action required)\b", Opts)]
    private static partial Regex SubjectProblem();

    [GeneratedRegex(
        @"\b(shipped|on (its|the|their) way|in transit|dispatched|is coming|has left|picked up|arriving|arrives|on the move|" +
        @"departed|en route|(expected|estimated|scheduled for) delivery|ships? (today|soon))\b", Opts)]
    private static partial Regex SubjectInTransit();

    // ---- body rules (whole phrases only)

    [GeneratedRegex(@"(?<!not |n't |never )\b(has been|have been|was|were|is now) delivered\b", Opts)]
    private static partial Regex BodyDelivered();

    [GeneratedRegex(@"\b((is|are|now|currently) out for delivery|arriving today|will be delivered today)\b", Opts)]
    private static partial Regex BodyOutForDelivery();

    [GeneratedRegex(
        @"\b(delivery (exception|attempt was made|was attempted|failed)|unable to deliver|could not be delivered|" +
        @"we missed you|missed (your )?delivery|return(ed|ing) to (the )?sender|(is|has been|was) delayed)\b", Opts)]
    private static partial Regex BodyProblem();

    [GeneratedRegex(@"\b((has|have) (been )?shipped|(is|are) on (its|the|their) way|in transit|(has|have) been dispatched|has left)\b", Opts)]
    private static partial Regex BodyInTransit();

    // ---- both

    [GeneratedRegex(@"\b(label (was |has been )?created|shipping label|ready to ship|preparing (to ship|your (order|package|shipment)))\b", Opts)]
    private static partial Regex LabelCreated();

    [GeneratedRegex(@"<(script|style|head)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HiddenBlocks();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"href\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex Href();

    [GeneratedRegex(@"https?://[^\s<>""']+", RegexOptions.IgnoreCase)]
    private static partial Regex PlainUrl();
}
