using WinUIMail.Core.Model;
using WinUIMail.Core.Shipping;

namespace WinUIMail.Core.Tests.Shipping;

public class ShippingEmailsTests
{
    [Theory]
    [InlineData("Shipped: \"Wireless Headphones\"", "shipment-tracking@amazon.com", true)]
    [InlineData("Your order is on its way", "store@example.com", true)]
    [InlineData("Lunch on Friday?", "friend@example.com", false)]
    [InlineData("Weekly newsletter", "mcinfo@ups.com", true)]
    public void Spots_shipping_emails(string subject, string from, bool expected) =>
        Assert.Equal(expected, ShippingEmails.LooksLikeShipping(subject, new EmailAddress(null, from)));

    [Theory]
    [InlineData("Delivered: Your Amazon.com order", PackageStatus.Delivered)]
    [InlineData("Your package was delivered", PackageStatus.Delivered)]
    [InlineData("FedEx Shipment 123456789999 Delivered", PackageStatus.Delivered)]
    [InlineData("Out for delivery: \"Wireless Headphones\"", PackageStatus.OutForDelivery)]
    [InlineData("UPS Update: Package Scheduled for Delivery Today", PackageStatus.OutForDelivery)]
    [InlineData("Delivery exception for your package", PackageStatus.Problem)]
    [InlineData("Your package is delayed", PackageStatus.Problem)]
    [InlineData("Shipped: \"Wireless Headphones\"", PackageStatus.InTransit)]
    [InlineData("USPS Expected Delivery on Tuesday", PackageStatus.InTransit)]
    [InlineData("Shipping label created", PackageStatus.LabelCreated)]
    [InlineData("Your package has not been delivered yet", PackageStatus.Unknown)]
    public void Reads_the_status_from_the_subject(string subject, PackageStatus expected) =>
        Assert.Equal(expected, ShippingEmails.ReadStatus(subject, null));

    [Fact]
    public void Body_progress_bars_and_notes_do_not_count()
    {
        const string body = "Ordered  Shipped  Out for delivery  Delivered\nSome deliveries may be delayed due to weather.";
        Assert.Equal(PackageStatus.Unknown, ShippingEmails.ReadStatus("An update on your order", body));
    }

    [Theory]
    [InlineData("Good news! Your package is out for delivery.", PackageStatus.OutForDelivery)]
    [InlineData("Your package was delivered at 2:14 PM, front door.", PackageStatus.Delivered)]
    [InlineData("Your order has shipped and is on its way.", PackageStatus.InTransit)]
    [InlineData("We missed you! We'll try again tomorrow.", PackageStatus.Problem)]
    public void Reads_the_status_from_the_text_when_the_subject_says_nothing(string body, PackageStatus expected) =>
        Assert.Equal(expected, ShippingEmails.ReadStatus("An update on your order", body));

    [Fact]
    public void Html_bodies_become_text_and_links()
    {
        var body = new MessageBody
        {
            HtmlBody = "<html><head><style>td{}</style></head><body><td>Tracking:</td><td>1Z5R89390357567127</td>" +
                       "<a href=\"https://www.ups.com/track?tracknum=1Z5R89390357567127&amp;x=1\">Track</a></body></html>",
        };
        Assert.Matches(@"Tracking:\s+1Z5R89390357567127", ShippingEmails.BodyText(body));
        Assert.DoesNotContain("td{}", ShippingEmails.BodyText(body));
        Assert.Equal(["https://www.ups.com/track?tracknum=1Z5R89390357567127&x=1"], ShippingEmails.Links(body));
    }
}
