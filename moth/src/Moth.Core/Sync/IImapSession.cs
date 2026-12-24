using Moth.Core.Security;
using Moth.Core.Accounts;
using Moth.Core.Model;

namespace Moth.Core.Sync;

/// <summary>A folder as the server lists it.</summary>
public sealed record RemoteFolder(string FullName, string DisplayName, char? Delimiter, FolderRole Role, bool CanSelect,
    RemoteFolderState? State = null);

/// <summary>
/// What a server says about a folder without opening it. When none of it changed since the last sync, neither did the
/// folder, as far as the server tells: <paramref name="ModSeq"/> goes up with every change, flags included, but not
/// every server has it. Without it a flag set elsewhere doesn't show, nor one message read while another is marked unread.
/// </summary>
public sealed record RemoteFolderState(uint UidValidity, uint UidNext, int Count, int Unread, ulong? ModSeq)
{
    /// <summary>The form kept in the database, to compare with the next one.</summary>
    public override string ToString() =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{UidValidity}:{UidNext}:{Count}:{Unread}:{ModSeq}");
}

/// <summary>State of a folder after it is opened.</summary>
public sealed record RemoteFolderStatus(uint UidValidity, uint? UidNext, int Count);

/// <summary>A message summary as fetched from the server.</summary>
public sealed record RemoteMessage(
    uint Uid,
    string? MessageId,
    string Subject,
    EmailAddress? From,
    IReadOnlyList<EmailAddress> To,
    IReadOnlyList<EmailAddress> Cc,
    DateTimeOffset Date,
    MessageFlags Flags,
    long Size,
    bool HasAttachments,
    string? InReplyTo = null,
    IReadOnlyList<string>? References = null);

/// <summary>
/// The IMAP operations the sync engine needs, so it can be unit tested without a server.
/// <see cref="MailKitImapSession"/> is the real implementation.
/// </summary>
public interface IImapSession : IAsyncDisposable
{
    /// <summary>Every folder. With <paramref name="withState"/> also the state of each, where the server gives it. Needs no open folder.</summary>
    Task<IReadOnlyList<RemoteFolder>> ListFoldersAsync(bool withState = false, CancellationToken ct = default);

    /// <summary>Selects a folder. Read-write so flags can be changed.</summary>
    Task<RemoteFolderStatus> OpenFolderAsync(string fullName, CancellationToken ct = default);

    /// <summary>Asks the server for a sign of life and any news of the open folder (IMAP NOOP). Throws when the connection is gone.</summary>
    Task CheckAsync(CancellationToken ct = default);

    /// <summary>All UIDs in the open folder, ascending.</summary>
    Task<IReadOnlyList<uint>> GetAllUidsAsync(CancellationToken ct = default);

    Task<IReadOnlyList<RemoteMessage>> FetchSummariesAsync(IReadOnlyList<uint> uids, CancellationToken ct = default);

    Task<IReadOnlyDictionary<uint, MessageFlags>> FetchFlagsAsync(IReadOnlyList<uint> uids, CancellationToken ct = default);

    /// <summary>Downloads the full RFC 822 message.</summary>
    Task<MimeKit.MimeMessage> FetchMessageAsync(uint uid, CancellationToken ct = default);

    /// <summary>
    /// Downloads just one attachment, the one at <paramref name="index"/> of <paramref name="expected"/> (the message's
    /// attachments as found when it was downloaded). Null when the server's description of the message doesn't match
    /// that list, so it isn't certain which part is meant: download the whole message instead.
    /// </summary>
    Task<MimeKit.MimeEntity?> FetchAttachmentAsync(uint uid, int index, IReadOnlyList<AttachmentInfo> expected, CancellationToken ct = default);

    Task AddFlagsAsync(IReadOnlyList<uint> uids, MessageFlags flags, CancellationToken ct = default);
    Task RemoveFlagsAsync(IReadOnlyList<uint> uids, MessageFlags flags, CancellationToken ct = default);

    /// <summary>Moves messages from the open folder to <paramref name="destinationFullName"/>.</summary>
    Task MoveAsync(IReadOnlyList<uint> uids, string destinationFullName, CancellationToken ct = default);

    /// <summary>
    /// Moves a folder (and everything inside it) under <paramref name="newParentFullName"/>, or to the
    /// top level when that is null, keeping its name. Returns the folder's new full name.
    /// </summary>
    Task<string> RenameFolderAsync(string fullName, string? newParentFullName, CancellationToken ct = default);

    /// <summary>
    /// Waits until the open folder changes on the server (mail arrives, is removed, or its flags change), or until
    /// <paramref name="maxWait"/> passes. Uses IMAP IDLE (instant) when the server has it, otherwise asks again
    /// after a short pause. True when something changed.
    /// </summary>
    Task<bool> WaitForChangeAsync(TimeSpan maxWait, CancellationToken ct = default);

    /// <summary>Copies messages from the open folder to <paramref name="destinationFullName"/>.</summary>
    Task CopyAsync(IReadOnlyList<uint> uids, string destinationFullName, CancellationToken ct = default);

    /// <summary>Makes a folder called <paramref name="name"/> inside <paramref name="parentFullName"/> (or at the top level). Returns its full name.</summary>
    Task<string> CreateFolderAsync(string? parentFullName, string name, CancellationToken ct = default);

    /// <summary>Gives a folder a new name in the same place. Returns its new full name.</summary>
    Task<string> RenameFolderInPlaceAsync(string fullName, string newName, CancellationToken ct = default);

    /// <summary>Deletes a folder and the mail in it.</summary>
    Task DeleteFolderAsync(string fullName, CancellationToken ct = default);

    /// <summary>Marks messages \Deleted and expunges them from the open folder.</summary>
    Task DeleteAsync(IReadOnlyList<uint> uids, CancellationToken ct = default);

    /// <summary>UIDs in the open folder of messages with this Message-ID (without angle brackets).</summary>
    Task<IReadOnlyList<uint>> FindByMessageIdAsync(string messageId, CancellationToken ct = default);

    /// <summary>Adds a message to a folder (IMAP APPEND), e.g. a copy of sent mail into Sent. Needs no open folder.</summary>
    Task AppendAsync(string folderFullName, MimeKit.MimeMessage message, MessageFlags flags, CancellationToken ct = default);

    /// <summary>
    /// UIDs in the open folder of messages containing every word of <paramref name="text"/> (in the subject, the
    /// addresses or the text), ascending. Searches on the server, so it finds mail that was never downloaded.
    /// </summary>
    Task<IReadOnlyList<uint>> SearchAsync(string text, CancellationToken ct = default);
}

/// <summary>Opens authenticated IMAP sessions.</summary>
public interface IImapSessionFactory
{
    Task<IImapSession> ConnectAsync(MailAccount account, MailCredential credential, CancellationToken ct = default);
}
