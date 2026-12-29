using System.Text.RegularExpressions;
using Moth.Core.Model;

namespace Moth.Core.Shipping;

/// <summary>
/// The tracking numbers in something the person pasted or typed, and what it says happened to them. This is how
/// packages from mail Moth can't read (another mail app or website) get on the list.
/// </summary>
public sealed partial record PastedPackages(IReadOnlyList<FoundTrackingNumber> Numbers, PackageStatus Status)
{
    /// <param name="text">A shipping email's text, a tracking number, or a list of them.</param>
    /// <param name="html">The same with its formatting, if it was copied with it. Only this has the links to carriers.</param>
    public static PastedPackages Read(string? text, string? html)
    {
        var body = new MessageBody { TextBody = text, HtmlBody = html };
        var words = ShippingEmails.BodyText(body);
        if (JustNumbers(words) is { } listed) return new PastedPackages(listed, PackageStatus.Unknown);

        var numbers = TrackingNumbers.Find(words, shippingContext: true)
            .Concat(TrackingNumbers.FindInLinks(ShippingEmails.Links(body)))
            .DistinctBy(n => n.Number)
            .ToList();

        // Copied Amazon emails often name only the order. A tracking number, when there is one, says more.
        if (words.Contains("Amazon", StringComparison.OrdinalIgnoreCase) && numbers.All(n => n.Carrier != Carrier.Amazon))
            numbers.AddRange(AmazonOrder().Matches(words).Select(m => m.Value).Distinct()
                .Select(order => new FoundTrackingNumber(Carrier.Amazon, order)));

        // A number of an unknown carrier, written in groups.
        if (numbers.Count == 0 && !words.Trim().Contains('\n') && NumberIn(words) is { } typed) numbers.Add(typed);

        return new PastedPackages(numbers, ShippingEmails.ReadStatus(null, words));
    }

    /// <summary>The numbers when the text is nothing but tracking numbers, one to a line; otherwise null.</summary>
    private static List<FoundTrackingNumber>? JustNumbers(string words)
    {
        var lines = words.Split(['\r', '\n', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var numbers = lines.Select(NumberIn).OfType<FoundTrackingNumber>().ToList();
        if (numbers.Count == 0 || numbers.Count < lines.Length) return null;
        // "USPS 9205..." reads as one long number of an unknown carrier. With words in it, it's text to search.
        if (lines.Zip(numbers).Any(x => x.Second.Carrier == Carrier.Unknown && x.First.Any(char.IsWhiteSpace))) return null;
        return numbers.DistinctBy(n => n.Number).ToList();
    }

    /// <summary>
    /// The line as a tracking number, or null. Any short sentence could be the number of an unknown carrier, so those
    /// count only when they're mostly digits, as real ones are.
    /// </summary>
    private static FoundTrackingNumber? NumberIn(string line) =>
        TrackingNumbers.Identify(line) is { } found &&
        (found.Carrier != Carrier.Unknown || found.Number.Count(char.IsAsciiDigit) * 2 >= found.Number.Length) ? found : null;

    [GeneratedRegex(@"\b\d{3}-\d{7}-\d{7}\b")]
    private static partial Regex AmazonOrder();
}
