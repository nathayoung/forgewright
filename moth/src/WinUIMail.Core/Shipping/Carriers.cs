namespace WinUIMail.Core.Shipping;

/// <summary>The shipping companies Moth recognizes tracking numbers for.</summary>
public enum Carrier
{
    Unknown = 0,
    Ups = 1,
    FedEx = 2,
    Usps = 3,
    Dhl = 4,
    Amazon = 5,
}

public static class Carriers
{
    /// <summary>The name people know the carrier by.</summary>
    public static string Name(Carrier carrier) => carrier switch
    {
        Carrier.Ups => "UPS",
        Carrier.FedEx => "FedEx",
        Carrier.Usps => "USPS",
        Carrier.Dhl => "DHL",
        Carrier.Amazon => "Amazon",
        _ => "Unknown carrier",
    };

    /// <summary>
    /// True for an Amazon order number such as 114-8128511-9509858. Amazon's emails often name only
    /// the order, not the carrier's tracking number, so such packages are tracked by order.
    /// </summary>
    public static bool IsAmazonOrder(string number) =>
        number.Length == 19 && number[3] == '-' && number[11] == '-' &&
        number.Where((c, i) => i is not (3 or 11)).All(char.IsAsciiDigit);

    /// <summary>"Order 114-8128511-9509858" for an Amazon order, else the number itself.</summary>
    public static string DisplayNumber(string number) => IsAmazonOrder(number) ? $"Order {number}" : number;

    /// <summary>The carrier's own tracking page for <paramref name="trackingNumber"/>, or null for an unknown carrier.</summary>
    public static Uri? TrackingPage(Carrier carrier, string trackingNumber)
    {
        var n = Uri.EscapeDataString(trackingNumber);
        return carrier switch
        {
            Carrier.Ups => new Uri($"https://www.ups.com/track?tracknum={n}"),
            Carrier.FedEx => new Uri($"https://www.fedex.com/fedextrack/?trknbr={n}"),
            Carrier.Usps => new Uri($"https://tools.usps.com/go/TrackConfirmAction?tLabels={n}"),
            Carrier.Dhl => new Uri($"https://www.dhl.com/global-en/home/tracking.html?tracking-id={n}&submit=1"),
            Carrier.Amazon when IsAmazonOrder(trackingNumber) => new Uri($"https://www.amazon.com/gp/your-account/order-details?orderID={n}"),
            Carrier.Amazon => new Uri($"https://track.amazon.com/tracking/{n}"),
            _ => null,
        };
    }
}
