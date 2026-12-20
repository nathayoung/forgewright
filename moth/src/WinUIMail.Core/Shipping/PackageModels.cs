namespace WinUIMail.Core.Shipping;

/// <summary>A tracked package, as stored in packages.db.</summary>
public sealed record TrackedPackage
{
    public long Id { get; init; }
    public required string TrackingNumber { get; init; }
    public Carrier Carrier { get; init; }
    /// <summary>The person's own name for it ("New headphones"), if they gave one.</summary>
    public string? Name { get; init; }
    /// <summary>Who sent the latest email about it, such as "Amazon.com".</summary>
    public string? Sender { get; init; }
    /// <summary>Subject of the latest email about it.</summary>
    public string? Subject { get; init; }
    public PackageStatus Status { get; init; }
    /// <summary>When the latest email about it was sent (or when it was added by hand).</summary>
    public DateTimeOffset UpdatedAt { get; init; }
    public DateTimeOffset AddedAt { get; init; }
    public Guid? AccountId { get; init; }
    /// <summary>Local id (in mail.db) of the latest email about it. It can go stale when that email is deleted.</summary>
    public long? MailMessageId { get; init; }
    /// <summary>Typed in by the person rather than found in an email.</summary>
    public bool IsManual { get; init; }
    /// <summary>Removed from the list. Kept so the same emails don't add it back.</summary>
    public bool IsHidden { get; init; }

    public bool IsDelivered => Status == PackageStatus.Delivered;

    /// <summary>The name to show: the person's own, else the sender, else the carrier.</summary>
    public string Title => !string.IsNullOrWhiteSpace(Name) ? Name
        : !string.IsNullOrWhiteSpace(Sender) ? Sender
        : $"{Carriers.Name(Carrier)} package";

    /// <summary>True while it still belongs in "On the way": not delivered and heard of in the last <paramref name="staleAfter"/>.</summary>
    public bool IsActive(DateTimeOffset now, TimeSpan staleAfter) => !IsDelivered && now - UpdatedAt < staleAfter;
}

/// <summary>An email that mentions a tracking number.</summary>
public sealed record PackageSighting
{
    public string? Sender { get; init; }
    public string? Subject { get; init; }
    public PackageStatus Status { get; init; }
    public DateTimeOffset Date { get; init; }
    public Guid? AccountId { get; init; }
    public long? MailMessageId { get; init; }
}
