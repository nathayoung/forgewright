using Moth.Core.Security;
using MimeKit;
using Moth.Core.Accounts;
using Moth.Core.Model;
using Moth.Core.Sync;

namespace Moth.Core.Tests.Fakes;

/// <summary>In-process <see cref="IImapSession"/> over a <see cref="FakeMailServer"/>.</summary>
public sealed class FakeImapSession(FakeMailServer server, FakeImapSessionFactory? factory = null) : IImapSession
{
    private FakeFolder? _open;

    /// <summary>The folders opened, in order.</summary>
    public List<string> Opened { get; } = [];
    public int SummaryFetches { get; private set; }
    public int MessageFetches { get; private set; }
    public bool Disposed { get; private set; }

    private FakeFolder Open => _open ?? throw new InvalidOperationException("No folder open");

    public Task<IReadOnlyList<RemoteFolder>> ListFoldersAsync(bool withState = false, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<RemoteFolder>>(server.Folders.Values.Select(f =>
        {
            var name = f.Name.Split(FakeMailServer.Delimiter)[^1];
            var role = f.Name == "INBOX" ? FolderRole.Inbox : f.SpecialUse switch
            {
                @"\Trash" => FolderRole.Trash,
                @"\Sent" => FolderRole.Sent,
                @"\Drafts" => FolderRole.Drafts,
                @"\Junk" => FolderRole.Junk,
                _ => FolderRole.Other,
            };
            return new RemoteFolder(f.Name, role == FolderRole.Inbox ? "Inbox" : name, FakeMailServer.Delimiter, role, true,
                withState ? new RemoteFolderState(f.UidValidity, f.NextUid, f.Messages.Count, f.Unread, server.HasModSeq ? f.ModSeq : null) : null);
        }).ToList());

    public Task<RemoteFolderStatus> OpenFolderAsync(string fullName, CancellationToken ct = default)
    {
        _open = server.Folders[fullName];
        Opened.Add(fullName);
        return Task.FromResult(new RemoteFolderStatus(_open.UidValidity, _open.NextUid, _open.Messages.Count));
    }

    /// <summary>When set, the connection is dead: checking it throws.</summary>
    public bool Dead { get; set; }

    public Task CheckAsync(CancellationToken ct = default) =>
        Dead ? Task.FromException(new IOException("Connection lost")) : Task.CompletedTask;

    public Task<IReadOnlyList<uint>> GetAllUidsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<uint>>(Open.Messages.Select(m => m.Uid).Order().ToList());

    public Task<IReadOnlyList<RemoteMessage>> FetchSummariesAsync(IReadOnlyList<uint> uids, CancellationToken ct = default)
    {
        SummaryFetches++;
        var set = uids.ToHashSet();
        return Task.FromResult<IReadOnlyList<RemoteMessage>>(Open.Messages.Where(m => set.Contains(m.Uid)).Select(m =>
        {
            var from = m.Mime.From.Mailboxes.FirstOrDefault();
            return new RemoteMessage(m.Uid, m.Mime.MessageId, m.Mime.Subject ?? "",
                from is null ? null : new EmailAddress(from.Name, from.Address),
                m.Mime.To.Mailboxes.Select(a => new EmailAddress(a.Name, a.Address)).ToList(),
                m.Mime.Cc.Mailboxes.Select(a => new EmailAddress(a.Name, a.Address)).ToList(),
                m.Mime.Date, m.Flags, m.Raw().Length, m.Mime.Attachments.Any(),
                Core.Mail.MessageIds.Clean(m.Mime.InReplyTo), m.Mime.References.ToList());
        }).ToList());
    }

    public Task<IReadOnlyDictionary<uint, MessageFlags>> FetchFlagsAsync(IReadOnlyList<uint> uids, CancellationToken ct = default)
    {
        var set = uids.ToHashSet();
        return Task.FromResult<IReadOnlyDictionary<uint, MessageFlags>>(
            Open.Messages.Where(m => set.Contains(m.Uid)).ToDictionary(m => m.Uid, m => m.Flags));
    }

    public async Task<MimeMessage> FetchMessageAsync(uint uid, CancellationToken ct = default)
    {
        MessageFetches++;
        var folder = Open;
        if (factory?.BeforeFetch is { } wait) await wait(ct);
        return folder.Messages.FirstOrDefault(m => m.Uid == uid)?.Mime
               ?? throw new MailKit.MessageNotFoundException("The server did not return the requested message.");
    }

    /// <summary>Always "not sure", so the whole message is downloaded; the real thing is tested over <see cref="FakeImapServer"/>.</summary>
    public Task<MimeEntity?> FetchAttachmentAsync(uint uid, int index, IReadOnlyList<AttachmentInfo> expected, CancellationToken ct = default) =>
        Task.FromResult<MimeEntity?>(null);

    public Task AddFlagsAsync(IReadOnlyList<uint> uids, MessageFlags flags, CancellationToken ct = default)
    {
        foreach (var m in Open.Messages.Where(m => uids.Contains(m.Uid))) m.Flags |= flags;
        return Task.CompletedTask;
    }

    public Task RemoveFlagsAsync(IReadOnlyList<uint> uids, MessageFlags flags, CancellationToken ct = default)
    {
        foreach (var m in Open.Messages.Where(m => uids.Contains(m.Uid))) m.Flags &= ~flags;
        return Task.CompletedTask;
    }

    public Task MoveAsync(IReadOnlyList<uint> uids, string destinationFullName, CancellationToken ct = default)
    {
        server.Move(Open.Name, uids, destinationFullName);
        return Task.CompletedTask;
    }

    public List<(string From, string? NewParent)> Renames { get; } = [];

    public Task<string> RenameFolderAsync(string fullName, string? newParentFullName, CancellationToken ct = default)
    {
        Renames.Add((fullName, newParentFullName));
        var leaf = fullName.Split(FakeMailServer.Delimiter)[^1];
        var to = newParentFullName is null ? leaf : newParentFullName + FakeMailServer.Delimiter + leaf;
        if (!server.Rename(fullName, to)) throw new InvalidOperationException("RENAME failed");
        return Task.FromResult(to);
    }

    /// <summary>Notices new or removed messages in the open folder by checking every few milliseconds.</summary>
    public async Task<bool> WaitForChangeAsync(TimeSpan maxWait, CancellationToken ct = default)
    {
        var folder = Open;
        var count = folder.Messages.Count;
        var until = DateTime.UtcNow + maxWait;
        while (DateTime.UtcNow < until)
        {
            if (server.Failing) throw new IOException("Connection lost");
            if (folder.Messages.Count != count) return true;
            await Task.Delay(5, ct);
        }
        return false;
    }

    public Task CopyAsync(IReadOnlyList<uint> uids, string destinationFullName, CancellationToken ct = default)
    {
        foreach (var m in Open.Messages.Where(m => uids.Contains(m.Uid)).ToList())
            server.Folders[destinationFullName].Append(m.Mime, m.Flags);
        return Task.CompletedTask;
    }

    public Task<string> CreateFolderAsync(string? parentFullName, string name, CancellationToken ct = default)
    {
        var full = parentFullName is null ? name : parentFullName + FakeMailServer.Delimiter + name;
        if (server.Folders.ContainsKey(full)) throw new InvalidOperationException("Folder exists");
        server.AddFolder(full);
        return Task.FromResult(full);
    }

    public Task<string> RenameFolderInPlaceAsync(string fullName, string newName, CancellationToken ct = default)
    {
        var cut = fullName.LastIndexOf(FakeMailServer.Delimiter);
        var to = cut < 0 ? newName : fullName[..(cut + 1)] + newName;
        if (!server.Rename(fullName, to)) throw new InvalidOperationException("RENAME failed");
        return Task.FromResult(to);
    }

    public Task DeleteFolderAsync(string fullName, CancellationToken ct = default)
    {
        foreach (var name in server.Folders.Keys.Where(k => k == fullName || k.StartsWith(fullName + FakeMailServer.Delimiter)).ToList())
            server.Folders.Remove(name);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(IReadOnlyList<uint> uids, CancellationToken ct = default)
    {
        Open.Messages.RemoveAll(m => uids.Contains(m.Uid));
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<uint>> FindByMessageIdAsync(string messageId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<uint>>(Open.Messages.Where(m => m.Mime.MessageId == messageId).Select(m => m.Uid).ToList());

    public Task AppendAsync(string folderFullName, MimeMessage message, MessageFlags flags, CancellationToken ct = default)
    {
        server.Folders[folderFullName].Append(message, flags);
        return Task.CompletedTask;
    }

    public int Searches { get; private set; }

    /// <summary>Every word must appear in the subject, the sender, the recipients or the text (ignoring case).</summary>
    public Task<IReadOnlyList<uint>> SearchAsync(string text, CancellationToken ct = default)
    {
        Searches++;
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Task.FromResult<IReadOnlyList<uint>>(Open.Messages.Where(m =>
        {
            var hay = $"{m.Mime.Subject} {m.Mime.From} {m.Mime.To} {m.Mime.TextBody}";
            return words.All(w => hay.Contains(w, StringComparison.OrdinalIgnoreCase));
        }).Select(m => m.Uid).Order().ToList());
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

public sealed class FakeImapSessionFactory(FakeMailServer server) : IImapSessionFactory
{
    public List<FakeImapSession> Sessions { get; } = [];

    /// <summary>When set, every message download waits for this first.</summary>
    public Func<CancellationToken, Task>? BeforeFetch { get; set; }

    /// <summary>The OAuth access token this server accepts.</summary>
    public string AccessToken { get; set; } = "good-token";

    public List<MailCredential> Credentials { get; } = [];

    public Task<IImapSession> ConnectAsync(MailAccount account, MailCredential credential, CancellationToken ct = default)
    {
        Credentials.Add(credential);
        if (credential.Secret != (credential.IsOAuthToken ? AccessToken : server.Password))
            throw new MailKit.Security.AuthenticationException("Invalid credentials");
        var s = new FakeImapSession(server, this);
        Sessions.Add(s);
        return Task.FromResult<IImapSession>(s);
    }
}

public sealed class RecordingMailSender : Sending.IMailSender
{
    public List<(MailAccount Account, MailCredential Credential, MimeMessage Message)> Sent { get; } = [];

    /// <summary>When set, sending throws this (e.g. no connection).</summary>
    public Exception? FailWith { get; set; }

    public Task SendAsync(MailAccount account, MailCredential credential, MimeMessage message, CancellationToken ct = default)
    {
        if (FailWith is { } failure) throw failure;
        Sent.Add((account, credential, message));
        return Task.CompletedTask;
    }
}
