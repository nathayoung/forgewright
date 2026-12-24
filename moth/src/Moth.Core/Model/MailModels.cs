namespace Moth.Core.Model;

/// <summary>Standard IMAP system flags.</summary>
[Flags]
public enum MessageFlags
{
    None = 0,
    Seen = 1 << 0,
    Answered = 1 << 1,
    Flagged = 1 << 2,
    Deleted = 1 << 3,
    Draft = 1 << 4,
}

/// <summary>What a folder is for, from SPECIAL-USE attributes or common names.</summary>
public enum FolderRole
{
    Other = 0,
    Inbox = 1,
    Sent = 2,
    Drafts = 3,
    Trash = 4,
    Junk = 5,
    Archive = 6,
    All = 7,
    Flagged = 8,
}

/// <summary>An email address with an optional display name.</summary>
public sealed record EmailAddress(string? Name, string Address)
{
    public override string ToString() => string.IsNullOrEmpty(Name) ? Address : $"{Name} <{Address}>";
}

/// <summary>A folder as stored locally.</summary>
public sealed record MailFolder
{
    public long Id { get; init; }
    public Guid AccountId { get; init; }
    /// <summary>Server path, e.g. "INBOX" or "[Gmail]/Sent Mail". Unique per account.</summary>
    public required string FullName { get; init; }
    public required string DisplayName { get; init; }
    public FolderRole Role { get; init; }
    /// <summary>Hierarchy separator reported by the server, if any.</summary>
    public char? Delimiter { get; init; }
    /// <summary>False for \Noselect container folders.</summary>
    public bool CanSelect { get; init; } = true;
    /// <summary>UIDVALIDITY seen at the last sync; null before the first sync.</summary>
    public uint? UidValidity { get; init; }
    public DateTimeOffset? LastSyncedUtc { get; init; }
    /// <summary>What the server said about the folder at the last account sync (<see cref="Sync.RemoteFolderState"/>), to see whether it changed.</summary>
    public string? RemoteState { get; init; }

    /// <summary>The full name of the folder this one sits in, or null at the top level.</summary>
    public string? ParentFullName =>
        Delimiter is { } d && FullName.LastIndexOf(d) is var i and > 0 ? FullName[..i] : null;

    /// <summary>True if <paramref name="other"/> is this folder or is somewhere inside it.</summary>
    public bool Contains(MailFolder other) =>
        other.AccountId == AccountId &&
        (other.FullName == FullName || (Delimiter is { } d && other.FullName.StartsWith(FullName + d, StringComparison.Ordinal)));

    /// <summary>
    /// True if this folder can be moved under <paramref name="newParent"/> (null = top level):
    /// only ordinary folders move (not Inbox, Sent, Trash and the like), only within one account,
    /// only into ordinary folders or Inbox (never into Sent, Trash and the like), never into
    /// themselves or their own subfolders, and not to where they already are.
    /// </summary>
    public bool CanMoveTo(MailFolder? newParent) =>
        Role == FolderRole.Other && CanSelect && Delimiter is not null &&
        (newParent is null
            ? ParentFullName is not null
            : newParent.AccountId == AccountId && newParent.CanSelect &&
              newParent.Role is FolderRole.Other or FolderRole.Inbox &&
              !Contains(newParent) && newParent.FullName != ParentFullName);

    /// <summary>
    /// Like <see cref="CanMoveTo(MailFolder?)"/>, and also refuses folders inside a system
    /// container: a container that can't be opened and holds special folders, like Gmail's
    /// "[Gmail]" (its "Important" folder has no role but still can't hold other folders).
    /// <paramref name="accountFolders"/> is every folder of the account, containers included.
    /// </summary>
    public bool CanMoveTo(MailFolder? newParent, IEnumerable<MailFolder> accountFolders)
    {
        if (!CanMoveTo(newParent)) return false;
        if (newParent is null) return true;
        var containers = SystemContainers(accountFolders);
        for (var p = newParent.ParentFullName; p is not null; p = ParentOf(p, newParent.Delimiter))
            if (containers.Contains(p)) return false;
        return true;
    }

    /// <summary>Full names of containers that can't be opened and hold special folders (Gmail's "[Gmail]").</summary>
    public static IReadOnlySet<string> SystemContainers(IEnumerable<MailFolder> accountFolders)
    {
        var list = accountFolders.ToList();
        var selectable = list.Where(f => f.CanSelect).Select(f => f.FullName).ToHashSet(StringComparer.Ordinal);
        return list
            .Where(f => f.Role is not (FolderRole.Other or FolderRole.Inbox) && f.ParentFullName is not null)
            .Select(f => f.ParentFullName!)
            .Where(p => !selectable.Contains(p))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string? ParentOf(string fullName, char? delimiter) =>
        delimiter is { } d && fullName.LastIndexOf(d) is var i and > 0 ? fullName[..i] : null;
}

/// <summary>The list-view data for one message. The body is loaded on demand.</summary>
public sealed record MessageSummary
{
    public long Id { get; init; }
    public long FolderId { get; init; }
    public uint Uid { get; init; }
    /// <summary>RFC 5322 Message-ID header, without angle brackets.</summary>
    public string? MessageId { get; init; }
    public string Subject { get; init; } = "";
    public EmailAddress? From { get; init; }
    public IReadOnlyList<EmailAddress> To { get; init; } = [];
    public IReadOnlyList<EmailAddress> Cc { get; init; } = [];
    public DateTimeOffset Date { get; init; }
    public MessageFlags Flags { get; init; }
    public long Size { get; init; }
    /// <summary>First characters of the text, filled in once the body has been downloaded.</summary>
    public string? Preview { get; init; }
    public bool HasAttachments { get; init; }
    /// <summary>The Message-ID this one answers (In-Reply-To header), without angle brackets.</summary>
    public string? InReplyTo { get; init; }
    /// <summary>Message-IDs of the earlier messages in its conversation (References header), oldest first.</summary>
    public IReadOnlyList<string> References { get; init; } = [];

    public bool IsRead => Flags.HasFlag(MessageFlags.Seen);
    public bool IsFlagged => Flags.HasFlag(MessageFlags.Flagged);
}

public sealed record AttachmentInfo(string FileName, string ContentType, long Size);

/// <summary>A downloaded message body.</summary>
public sealed record MessageBody
{
    public long MessageId { get; init; }
    public string? TextBody { get; init; }
    public string? HtmlBody { get; init; }
    public IReadOnlyList<AttachmentInfo> Attachments { get; init; } = [];
    /// <summary>How to unsubscribe from the mailing list this came from (List-Unsubscribe header), if it says.</summary>
    public Mail.UnsubscribeInfo? Unsubscribe { get; init; }
    /// <summary>The calendar invitation inside the message (its text/calendar part), as iCalendar text.</summary>
    public string? InviteIcs { get; init; }
}
