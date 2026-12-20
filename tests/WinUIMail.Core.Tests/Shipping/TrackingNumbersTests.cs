using WinUIMail.Core.Shipping;

namespace WinUIMail.Core.Tests.Shipping;

public class TrackingNumbersTests
{
    [Theory]
    [InlineData("1Z5R89390357567127", Carrier.Ups)]
    [InlineData("1Z879E930346834440", Carrier.Ups)]
    [InlineData("986578788855", Carrier.FedEx)]
    [InlineData("477179081230", Carrier.FedEx)]
    [InlineData("9611020987654312345672", Carrier.FedEx)]
    [InlineData("9205590164917312751089", Carrier.Usps)]
    [InlineData("EC123456785US", Carrier.Usps)]
    [InlineData("TBA123456789012", Carrier.Amazon)]
    public void Recognizes_each_carrier_in_a_shipping_email(string number, Carrier carrier)
    {
        var found = TrackingNumbers.Find($"Your {Carriers.Name(carrier)} package is on its way. Tracking number: {number}. Thanks!", shippingContext: true);
        Assert.Equal([new FoundTrackingNumber(carrier, number)], found);
    }

    [Fact]
    public void Reads_numbers_written_in_groups_and_lowercase()
    {
        var found = TrackingNumbers.Find("USPS tracking: 9205 5901 6491 7312 7510 89\nUPS: 1z5r89390357567127", true);
        Assert.Equal(["9205590164917312751089", "1Z5R89390357567127"], found.Select(f => f.Number));
    }

    [Fact]
    public void Ignores_numbers_with_a_wrong_check_digit()
    {
        Assert.Empty(TrackingNumbers.Find("1Z5R89390357567128 986578788856 9205590164917312751088", true));
    }

    [Fact]
    public void Digit_only_numbers_need_a_shipping_email()
    {
        const string text = "FedEx invoice 986578788855 is attached.";
        Assert.Empty(TrackingNumbers.Find(text, shippingContext: false));
        Assert.Single(TrackingNumbers.Find(text, shippingContext: true));
    }

    [Fact]
    public void Ups_and_amazon_numbers_are_found_anywhere()
    {
        var found = TrackingNumbers.Find("ref 1Z5R89390357567127 and TBA123456789012", shippingContext: false);
        Assert.Equal([Carrier.Ups, Carrier.Amazon], found.Select(f => f.Carrier));
    }

    [Fact]
    public void Dhl_numbers_need_the_word_dhl()
    {
        Assert.Empty(TrackingNumbers.Find("Shipped! Tracking 3318810025", true));
        Assert.Equal(Carrier.Dhl, TrackingNumbers.Find("Shipped with DHL Express. Tracking 3318810025", true).Single().Carrier);
    }

    [Fact]
    public void Ignores_phone_numbers_and_order_numbers()
    {
        Assert.Empty(TrackingNumbers.Find("Order #112-1234567-1234567 shipped. Questions? Call 1-800-555-0199.", true));
    }

    [Fact]
    public void Finds_numbers_in_carrier_links_even_inside_redirects()
    {
        var found = TrackingNumbers.FindInLinks(
        [
            "https://www.ups.com/track?loc=en_US&tracknum=1Z879E930346834440&requester=ST",
            "https://click.example.com/r?u=https%3A%2F%2Ftools.usps.com%2Fgo%2FTrackConfirmAction%3FtLabels%3D9205590164917312751089",
            "https://www.fedex.com/fedextrack/?trknbr=123456789999",
            "https://example.com/unrelated?id=1",
        ]);
        Assert.Equal(
            [
                new FoundTrackingNumber(Carrier.Ups, "1Z879E930346834440"),
                new FoundTrackingNumber(Carrier.Usps, "9205590164917312751089"),
                new FoundTrackingNumber(Carrier.FedEx, "123456789999"), // the carrier's own link: no check digit needed
            ],
            found);
    }

    [Fact]
    public void Fedex_digit_numbers_need_the_word_fedex()
    {
        Assert.Empty(TrackingNumbers.Find("Your order shipped. Tracking 986578788855", true));
        Assert.Equal(Carrier.FedEx, TrackingNumbers.Find("Shipped with FedEx. Tracking 986578788855", true).Single().Carrier);
    }

    [Fact]
    public void Numbers_inside_web_addresses_are_not_tracking_numbers()
    {
        // From a real Amazon "Shipped" email: a product-category link whose id passes the FedEx check digit.
        const string text = "Shipped via FedEx? No.\nhttps://www.amazon.com/b/?node=221346946011&ref_=dt-cr\nTrack package";
        Assert.Empty(TrackingNumbers.Find(text, shippingContext: true));
    }

    [Fact]
    public void Amazon_track_package_links_give_the_order()
    {
        var found = TrackingNumbers.FindInLinks(
        [
            "https://www.amazon.com/gp/r.html?C=2C&U=https%3A%2F%2Fwww.amazon.com%2Fprogress-tracker%2Fpackage%3F_encoding%3DUTF8%26orderId%3D114-8128511-9509858%26packageIndex%3D0%26shipmentId%3DNB5sLMPPq",
            "https://www.amazon.com/progress-tracker/package?_encoding=UTF8&orderId=114-8128511-9509858&packageIndex=0",
        ]);
        Assert.Equal([new FoundTrackingNumber(Carrier.Amazon, "114-8128511-9509858")], found);
        Assert.Equal("https://www.amazon.com/gp/your-account/order-details?orderID=114-8128511-9509858",
            Carriers.TrackingPage(Carrier.Amazon, "114-8128511-9509858")!.ToString());
        Assert.Equal("Order 114-8128511-9509858", Carriers.DisplayNumber("114-8128511-9509858"));
    }

    [Theory]
    [InlineData("114-8128511-9509858", Carrier.Amazon, "114-8128511-9509858")]
    [InlineData(" 1z5r 8939 0357 5671 27 ", Carrier.Ups, "1Z5R89390357567127")]
    [InlineData("3318810025", Carrier.Dhl, "3318810025")]
    [InlineData("LX123456789DE-XYZ", Carrier.Unknown, "LX123456789DEXYZ")]
    public void Identifies_typed_in_numbers(string input, Carrier carrier, string number)
    {
        Assert.Equal(new FoundTrackingNumber(carrier, number), TrackingNumbers.Identify(input));
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("not a tracking number!")]
    public void Rejects_typed_in_text_that_is_not_a_number(string input) => Assert.Null(TrackingNumbers.Identify(input));

    [Fact]
    public void Every_known_carrier_has_a_tracking_page()
    {
        foreach (var carrier in Enum.GetValues<Carrier>().Where(c => c != Carrier.Unknown))
            Assert.StartsWith("https://", Carriers.TrackingPage(carrier, "X1")!.ToString());
        Assert.Null(Carriers.TrackingPage(Carrier.Unknown, "X1"));
    }
}
