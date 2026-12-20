namespace WinUIMail.Core.Sending;

/// <summary>
/// A message in the Outbox: written and sent by the person, waiting to go out. It waits for the undo-send delay,
/// until a time picked with Send later, or until the PC is back online. Kept in the mail database, so it survives
/// closing Moth.
/// </summary>
public sealed record OutboxItem
{
    public long Id { get; init; }
    public Guid AccountId { get; init; }

    /// <summary>The finished message (MIME), exactly as it will be sent.</summary>
    public required byte[] Mime { get; init; }

    public DateTimeOffset SendAtUtc { get; init; }
    public ComposeKind Kind { get; init; }

    /// <summary>The message it answers (marked answered once sent).</summary>
    public long? OriginalMessageId { get; init; }

    /// <summary>Why the last try failed (no connection, password changed...), or null.</summary>
    public string? LastError { get; init; }

    public DateTimeOffset CreatedUtc { get; init; }

    public MimeKit.MimeMessage ToMimeMessage()
    {
        using var stream = new MemoryStream(Mime);
        return MimeKit.MimeMessage.Load(stream);
    }
}

/// <summary>What happened to one Outbox message on a sending pass.</summary>
/// <param name="Item">The message.</param>
/// <param name="Sent">True once it has gone out.</param>
/// <param name="Problem">Why it failed (when not sent), or a note about filing it in Sent (when sent).</param>
public sealed record OutboxResult(OutboxItem Item, bool Sent, string? Problem);
