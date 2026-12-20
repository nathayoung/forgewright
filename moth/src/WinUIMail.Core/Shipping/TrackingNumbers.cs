using System.Net;
using System.Text.RegularExpressions;

namespace WinUIMail.Core.Shipping;

/// <summary>A tracking number found in an email or typed in, and whose it is.</summary>
public sealed record FoundTrackingNumber(Carrier Carrier, string Number);

/// <summary>
/// Finds parcel tracking numbers in text and links. Each carrier's numbers have a fixed shape and
/// most end in a check digit, so random numbers (order numbers, phone numbers) rarely pass.
/// Numbers made only of digits are accepted only from emails that look like shipping emails,
/// and 10-digit DHL numbers only when the email also says "DHL".
/// </summary>
public static partial class TrackingNumbers
{
    /// <summary>
    /// The tracking numbers in <paramref name="text"/>, each once, in the order they appear.
    /// <paramref name="shippingContext"/>: the email is about a shipment (see <see cref="ShippingEmails.LooksLikeShipping"/>).
    /// </summary>
    public static IReadOnlyList<FoundTrackingNumber> Find(string? text, bool shippingContext)
    {
        var found = new List<FoundTrackingNumber>();
        if (string.IsNullOrWhiteSpace(text)) return found;
        // Numbers inside web addresses are ids of pages and products, not tracking numbers
        // (links to carrier pages are read by FindInLinks).
        text = Url().Replace(text, " ");
        var mentions = new Mentions(DhlWord().IsMatch(text), FedExWord().IsMatch(text));

        foreach (Match m in Candidate().Matches(text))
        {
            var compact = Compact(m.Value);
            if (Classify(compact, shippingContext, mentions) is { } carrier) Add(found, carrier, compact);
        }
        return found;
    }

    /// <summary>
    /// Tracking numbers in links to a carrier's tracking page, including links wrapped by a
    /// sender's click counter (the carrier link is inside, URL-encoded).
    /// </summary>
    public static IReadOnlyList<FoundTrackingNumber> FindInLinks(IEnumerable<string> urls)
    {
        var found = new List<FoundTrackingNumber>();
        foreach (var raw in urls)
        {
            // Unwrap up to two layers of URL encoding (redirect links).
            var url = raw;
            for (var i = 0; i < 2 && url.Contains('%'); i++) url = WebUtility.UrlDecode(url);

            foreach (Match m in CarrierLink().Matches(url))
            {
                var carrier = HostCarrier(m.Groups["host"].Value);
                foreach (var part in m.Groups["value"].Value.Split([',', '|', ' ', '+'], StringSplitOptions.RemoveEmptyEntries))
                {
                    var compact = Compact(part);
                    if (compact.Length is < 8 or > 40 || !compact.All(char.IsAsciiLetterOrDigit)) continue;
                    // The carrier's own page names the carrier, so no check digit is needed.
                    Add(found, Classify(compact, true, Mentions.All) ?? carrier, compact);
                }
            }

            // Amazon hides the carrier's number; its "Track package" links name the order instead.
            foreach (Match m in AmazonOrderLink().Matches(url))
                Add(found, Carrier.Amazon, m.Groups["order"].Value);
        }
        return found;
    }

    /// <summary>
    /// A number the person typed in: its carrier if the shape is known, <see cref="Carrier.Unknown"/>
    /// for anything else that could be a tracking number (8 to 40 letters and digits), or null.
    /// Spaces and dashes are ignored.
    /// </summary>
    public static FoundTrackingNumber? Identify(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var compact = Compact(input);
        if (compact.Length is < 8 or > 40 || !compact.All(char.IsAsciiLetterOrDigit)) return null;
        if (Carriers.IsAmazonOrder(input.Trim())) return new FoundTrackingNumber(Carrier.Amazon, input.Trim());
        return new FoundTrackingNumber(Classify(compact, true, Mentions.All) ?? Carrier.Unknown, compact);
    }

    /// <summary>Uppercase, with spaces and dashes taken out.</summary>
    public static string Compact(string s) =>
        new(s.Where(c => !char.IsWhiteSpace(c) && c != '-').Select(char.ToUpperInvariant).ToArray());

    private static void Add(List<FoundTrackingNumber> found, Carrier carrier, string number)
    {
        if (!found.Any(f => f.Number == number)) found.Add(new FoundTrackingNumber(carrier, number));
    }

    /// <summary>Which carriers the email names. Digit-only DHL and FedEx numbers count only when it does.</summary>
    internal readonly record struct Mentions(bool Dhl, bool FedEx)
    {
        public static Mentions All => new(true, true);
    }

    /// <summary>The carrier whose rules <paramref name="n"/> (compact form) passes, or null.</summary>
    internal static Carrier? Classify(string n, bool shippingContext, Mentions mentions)
    {
        if (n.Length == 18 && n.StartsWith("1Z", StringComparison.Ordinal) && UpsCheck(n)) return Carrier.Ups;
        if (n.Length == 15 && n.StartsWith("TBA", StringComparison.Ordinal) && n[3..].All(char.IsAsciiDigit)) return Carrier.Amazon;

        // International post (UPU S10), such as EC123456785US. USPS tracks these when they reach the US.
        if (n.Length == 13 && char.IsAsciiLetter(n[0]) && char.IsAsciiLetter(n[1]) && n[2..11].All(char.IsAsciiDigit) &&
            char.IsAsciiLetter(n[11]) && char.IsAsciiLetter(n[12]) && S10Check(n))
            return shippingContext ? Carrier.Usps : null;

        if (!n.All(char.IsAsciiDigit) || !shippingContext) return null;
        return n.Length switch
        {
            // A check digit alone lets one random number in ten through, so FedEx numbers
            // (12, 15 or 22 digits) also need the email to say "FedEx".
            22 when n.StartsWith("96", StringComparison.Ordinal) => mentions.FedEx && Mod10Weighted31(n[^15..]) ? Carrier.FedEx : null,
            20 or 22 when n[0] == '9' && n[1] is >= '1' and <= '5' && Mod10Weighted31(n) => Carrier.Usps,
            12 when mentions.FedEx && FedEx12Check(n) => Carrier.FedEx,
            15 when mentions.FedEx && Mod10Weighted31(n) => Carrier.FedEx,
            10 when mentions.Dhl && DhlCheck(n) => Carrier.Dhl,
            _ => null,
        };
    }

    // ------------------------------------------------------------ check digits

    /// <summary>UPS: after "1Z", letters count as (code - 63) mod 10, every second character doubles.</summary>
    internal static bool UpsCheck(string n)
    {
        var body = n[2..];
        var sum = 0;
        for (var i = 0; i < 15; i++)
        {
            var c = body[i];
            var v = char.IsAsciiDigit(c) ? c - '0' : char.IsAsciiLetterUpper(c) ? (c - 63) % 10 : -100;
            if (v < 0) return false;
            sum += i % 2 == 1 ? v * 2 : v;
        }
        return char.IsAsciiDigit(body[15]) && (10 - sum % 10) % 10 == body[15] - '0';
    }

    /// <summary>USPS and FedEx Ground: weights 3 and 1 from the right, check digit last.</summary>
    internal static bool Mod10Weighted31(string digits)
    {
        var sum = 0;
        for (int i = digits.Length - 2, w = 3; i >= 0; i--, w = w == 3 ? 1 : 3) sum += (digits[i] - '0') * w;
        return (10 - sum % 10) % 10 == digits[^1] - '0';
    }

    /// <summary>FedEx Express 12-digit: weights 1, 3, 7 from the right, sum mod 11 mod 10.</summary>
    internal static bool FedEx12Check(string n)
    {
        int[] weights = [1, 3, 7];
        var sum = 0;
        for (int i = 10, k = 0; i >= 0; i--, k++) sum += (n[i] - '0') * weights[k % 3];
        return sum % 11 % 10 == n[11] - '0';
    }

    /// <summary>UPU S10: weights 8 6 4 2 3 5 9 7 over the 8 serial digits.</summary>
    internal static bool S10Check(string n)
    {
        int[] weights = [8, 6, 4, 2, 3, 5, 9, 7];
        var sum = 0;
        for (var i = 0; i < 8; i++) sum += (n[2 + i] - '0') * weights[i];
        var check = 11 - sum % 11;
        check = check switch { 10 => 0, 11 => 5, _ => check };
        return check == n[10] - '0';
    }

    /// <summary>DHL Express 10-digit: first nine digits mod 7.</summary>
    internal static bool DhlCheck(string n) => long.Parse(n[..9]) % 7 == n[9] - '0';

    private static Carrier HostCarrier(string host)
    {
        host = host.ToLowerInvariant();
        if (host.Contains("ups.")) return Carrier.Ups;
        if (host.Contains("fedex.")) return Carrier.FedEx;
        if (host.Contains("usps.")) return Carrier.Usps;
        if (host.Contains("dhl.")) return Carrier.Dhl;
        if (host.Contains("amazon.")) return Carrier.Amazon;
        return Carrier.Unknown;
    }

    // Letters and digits, possibly written in groups of four with single spaces ("9400 1118 9922 ...").
    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:\d{4}(?: \d{4}){2,5}(?: \d{1,3})?(?![ ]?\d)|[A-Za-z0-9]{10,30})(?![A-Za-z0-9])")]
    private static partial Regex Candidate();

    [GeneratedRegex(@"\bDHL\b", RegexOptions.IgnoreCase)]
    private static partial Regex DhlWord();

    [GeneratedRegex(@"\bFed\s?Ex\b", RegexOptions.IgnoreCase)]
    private static partial Regex FedExWord();

    [GeneratedRegex(@"(https?://|www\.)[^\s<>""')]+", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    // Amazon's own tracking links: progress-tracker/package?...orderId=114-1234567-1234567
    [GeneratedRegex(@"amazon\.[a-z.]+/(?:progress-tracker/package|gp/your-account/ship-track|gp/css/shiptrack)[^\s""'<>]*?[?&]order[Ii][Dd]=(?<order>\d{3}-\d{7}-\d{7})", RegexOptions.IgnoreCase)]
    private static partial Regex AmazonOrderLink();

    // A carrier tracking link and the parameter (or path part) that holds the number.
    [GeneratedRegex(
        @"https?://(?<host>[a-z0-9.-]*(?:ups|fedex|usps|dhl|amazon)\.[a-z.]+)/[^\s""'<>]*?" +
        @"(?:[?&](?:tracknum|tracknums|trackNums|InquiryNumber\d?|trknbr|tracknumbers|tLabels|qtc_tLabels\d?|tracking-id|AWB|trackingNumber|tracking_number)=|/tracking/)" +
        @"(?<value>[A-Za-z0-9, |+-]+)",
        RegexOptions.IgnoreCase)]
    private static partial Regex CarrierLink();
}
