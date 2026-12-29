using Moth.Core.Shipping;

namespace Moth.Core.Tests.Shipping;

public class PastedPackagesTests
{
    private const string Usps = "9205590164917312751089";
    private const string Ups = "1Z5R89390357567127";
    private const string FedEx = "986578788855";
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-29T12:00:00Z");

    private static string[] Numbers(string? text, string? html = null) =>
        PastedPackages.Read(text, html).Numbers.Select(n => n.Number).ToArray();

    [Fact]
    public void Reads_the_number_and_status_from_an_email()
    {
        var pasted = PastedPackages.Read($"Good news!\nYour order has shipped.\nTracking number: {Usps}\nQuestions? Call 4155550123", null);
        Assert.Equal([new FoundTrackingNumber(Carrier.Usps, Usps)], pasted.Numbers);
        Assert.Equal(PackageStatus.InTransit, pasted.Status);
    }

    [Fact]
    public void Reads_a_number_that_is_only_in_a_link() =>
        Assert.Equal([Ups], Numbers("Track your package", $"<a href=\"https://www.ups.com/track?tracknum={Ups}\">Track</a>"));

    [Fact]
    public void Reads_formatted_text_without_plain_text() => Assert.Equal([Usps], Numbers(null, $"<p>USPS {Usps}</p>"));

    [Fact]
    public void Finds_several_in_an_email_once_each() =>
        Assert.Equal([Usps, Ups], Numbers($"Shipped: {Usps} and {Ups}, that is {Usps}"));

    [Theory]
    [InlineData(FedEx)]
    [InlineData(" 9865 7878 8855 \r\n")]
    public void Recognizes_a_number_on_its_own(string text) =>
        Assert.Equal([new FoundTrackingNumber(Carrier.FedEx, FedEx)], PastedPackages.Read(text, null).Numbers);

    [Fact]
    public void Reads_a_list_of_numbers() =>
        Assert.Equal([FedEx, Ups, "114-1234567-1234567"], Numbers($"{FedEx}\r\n{Ups}\r\n\r\n114-1234567-1234567"));

    [Fact]
    public void Takes_a_typed_number_of_a_carrier_it_does_not_know() =>
        Assert.Equal([new FoundTrackingNumber(Carrier.Unknown, "YT2012345678901234")], PastedPackages.Read("YT2012345678901234", null).Numbers);

    [Fact]
    public void Takes_a_typed_number_of_an_unknown_carrier_written_in_groups() =>
        Assert.Equal(["YT2012345678901234"], Numbers("YT20 1234 5678 9012 34"));

    [Fact]
    public void Reads_an_amazon_order_from_the_text() =>
        Assert.Equal([new FoundTrackingNumber(Carrier.Amazon, "114-1234567-1234567")],
            PastedPackages.Read("Your Amazon.com order #114-1234567-1234567 has shipped", null).Numbers);

    [Fact]
    public void An_amazon_tracking_number_beats_the_order() =>
        Assert.Equal(["TBA123456789012"], Numbers("Amazon order 114-1234567-1234567, tracking TBA123456789012"));

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("deliveries")]
    [InlineData("See you at 5 on Friday 2026-12-28")]
    [InlineData("Thanks for your order!\nWe'll write again when it ships.")]
    public void Finds_nothing_in_other_text(string? text) => Assert.Empty(Numbers(text));

    [Fact]
    public async Task Adding_uses_the_emails_status()
    {
        await using var t = await TempPackageStore.CreateAsync();
        var p = await t.Store.AddManualAsync(new(Carrier.Ups, Ups), "Boots", Now, PackageStatus.InTransit);
        Assert.Equal((PackageStatus.InTransit, "Boots", true), (p.Status, p.Name, p.IsManual));
    }

    [Fact]
    public async Task A_later_email_updates_the_status_and_keeps_the_name()
    {
        await using var t = await TempPackageStore.CreateAsync();
        await t.Store.AddManualAsync(new(Carrier.Ups, Ups), "Boots", Now, PackageStatus.InTransit);
        var p = await t.Store.AddManualAsync(new(Carrier.Ups, Ups), null, Now.AddDays(1), PackageStatus.OutForDelivery);
        Assert.Equal((PackageStatus.OutForDelivery, "Boots", Now.AddDays(1)), (p.Status, p.Name, p.UpdatedAt));
    }

    [Fact]
    public async Task An_older_email_never_undoes_delivered()
    {
        await using var t = await TempPackageStore.CreateAsync();
        await t.Store.AddManualAsync(new(Carrier.Ups, Ups), null, Now, PackageStatus.Delivered);
        var p = await t.Store.AddManualAsync(new(Carrier.Ups, Ups), null, Now.AddDays(1), PackageStatus.InTransit);
        Assert.Equal((PackageStatus.Delivered, Now), (p.Status, p.UpdatedAt));
    }

    [Fact]
    public async Task Adding_without_a_status_keeps_what_is_known()
    {
        await using var t = await TempPackageStore.CreateAsync();
        await t.Store.AddManualAsync(new(Carrier.Ups, Ups), null, Now, PackageStatus.InTransit);
        var p = await t.Store.AddManualAsync(new(Carrier.Ups, Ups), "Boots", Now.AddDays(1));
        Assert.Equal((PackageStatus.InTransit, "Boots", Now), (p.Status, p.Name, p.UpdatedAt));
    }

    [Fact]
    public async Task Pasting_keeps_the_link_to_an_email_Moth_found_itself()
    {
        await using var t = await TempPackageStore.CreateAsync();
        await t.Store.RecordSightingAsync(new(Carrier.Ups, Ups),
            new PackageSighting { Sender = "Shop", Subject = "Shipped", Status = PackageStatus.InTransit, Date = Now, MailMessageId = 7 }, Now);
        var p = await t.Store.AddManualAsync(new(Carrier.Ups, Ups), null, Now.AddDays(1), PackageStatus.OutForDelivery);
        Assert.Equal((PackageStatus.OutForDelivery, "Shop", 7L), (p.Status, p.Sender, p.MailMessageId));
    }
}
