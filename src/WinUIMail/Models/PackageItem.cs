using System.Globalization;
using WinUIMail.Core.Shipping;

namespace WinUIMail.Models;

/// <summary>One package card on the Packages page.</summary>
public sealed class PackageItem(TrackedPackage package)
{
    public TrackedPackage Package { get; } = package;

    public long Id => Package.Id;

    public string Title => Package.Title;

    /// <summary>"UPS · 1Z5R89390357567127".</summary>
    public string CarrierAndNumber => $"{Carriers.Name(Package.Carrier)} · {Carriers.DisplayNumber(Package.TrackingNumber)}";

    public string StatusText => ShippingEmails.Describe(Package.Status);

    /// <summary>"Updated Dec 18" (or "Added" for a number typed in with no email yet).</summary>
    public string UpdatedText
    {
        get
        {
            var local = Package.UpdatedAt.ToLocalTime();
            var day = local.Date == DateTime.Today ? $"today at {local:t}"
                : local.Date == DateTime.Today.AddDays(-1) ? $"yesterday at {local:t}"
                : local.ToString("ddd, MMM d", CultureInfo.CurrentCulture);
            return Package.IsManual && Package.Sender is null ? $"Added {day}" : $"Updated {day}";
        }
    }

    /// <summary>Subject of the latest email about it, if any.</summary>
    public string Subject => Package.Subject ?? string.Empty;

    public bool HasSubject => !string.IsNullOrWhiteSpace(Package.Subject);

    public bool HasEmail => Package.MailMessageId is not null;

    /// <summary>Segoe Fluent Icons glyph for the status.</summary>
    public string StatusGlyph => Package.Status switch
    {
        PackageStatus.Delivered => "\uE73E",      // check mark
        PackageStatus.OutForDelivery => "\uE804", // car
        PackageStatus.Problem => "\uE7BA",        // warning
        PackageStatus.LabelCreated => "\uE8EC",   // tag
        _ => "\uE7B8",                            // package
    };

    public bool IsDelivered => Package.Status == PackageStatus.Delivered;

    public bool IsProblem => Package.Status == PackageStatus.Problem;

    /// <summary>Neither delivered nor a problem: the icon uses the accent color.</summary>
    public bool IsOther => !IsDelivered && !IsProblem;

    public Uri? TrackingPage => Carriers.TrackingPage(Package.Carrier, Package.TrackingNumber);

    public bool CanTrack => TrackingPage is not null;

    /// <summary>"Track on UPS".</summary>
    public string TrackText => $"Track on {Carriers.Name(Package.Carrier)}";

    public string DeliveredMenuText => Package.IsDelivered ? "Mark as not delivered" : "Mark as delivered";
}
