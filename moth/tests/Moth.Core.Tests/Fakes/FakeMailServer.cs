using MimeKit;
using Moth.Core.Model;

namespace Moth.Core.Tests.Fakes;

/// <summary>In-memory mailbox state shared by <see cref="FakeImapSession"/> and <see cref="FakeImapServer"/>.</summary>
public sealed class FakeMailServer
{
    public const char Delimiter = '/';
    private readonly object _gate = new();

    public string UserName { get; set; } = "user@example.com";
    public string Password { get; set; } = "secret";
    public Dictionary<string, FakeFolder> Folders { get; } = new(StringComparer.Ordinal);

    /// <summary>Whether folder states include a number that goes up with every change (CONDSTORE), as Gmail's do.</summary>
    public bool HasModSeq { get; set; } = true;

    /// <summary>When true, waiting sessions lose their connection (for reconnect tests).</summary>
    public volatile bool Failing;

    public FakeMailServer()
    {
        AddFolder("INBOX");
    }

    public FakeFolder AddFolder(string name, string? specialUse = null, uint uidValidity = 1000)
    {
        var f = new FakeFolder(name, specialUse, uidValidity);
        Folders[name] = f;
        return f;
    }

    public FakeMessage Add(string folder, MimeMessage message, MessageFlags flags = MessageFlags.None)
    {
        lock (_gate) return Folders[folder].Append(message, flags);
    }

    public FakeMessage Add(string folder, string subject, string from = "alice@example.com",
        DateTimeOffset? date = null, MessageFlags flags = MessageFlags.None, string body = "Hello there") =>
        Add(folder, Message(subject, from, date, body), flags);

    public static MimeMessage Message(string subject, string from = "alice@example.com", DateTimeOffset? date = null,
        string body = "Hello there")
    {
        var m = new MimeMessage();
        m.From.Add(new MailboxAddress("Alice", from));
        m.To.Add(new MailboxAddress("User", "user@example.com"));
        m.Subject = subject;
        m.Date = date ?? new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        m.MessageId = MimeKit.Utils.MimeUtils.GenerateMessageId("example.com");
        m.Body = new TextPart("plain") { Text = body };
        return m;
    }

    /// <summary>IMAP RENAME: renames the folder and everything inside it. False if it can't.</summary>
    public bool Rename(string from, string to)
    {
        lock (_gate)
        {
            if (!Folders.ContainsKey(from) || Folders.ContainsKey(to) || from == "INBOX") return false;
            foreach (var name in Folders.Keys.Where(n => n == from || n.StartsWith(from + Delimiter, StringComparison.Ordinal)).ToList())
            {
                var old = Folders[name];
                Folders.Remove(name);
                var moved = new FakeFolder(to + name[from.Length..], old.SpecialUse, old.UidValidity) { NextUid = old.NextUid };
                moved.Messages.AddRange(old.Messages);
                Folders[moved.Name] = moved;
            }
            return true;
        }
    }

    public void Move(string from, IEnumerable<uint> uids, string to)
    {
        lock (_gate)
        {
            var src = Folders[from];
            var dst = Folders[to];
            foreach (var uid in uids.ToList())
            {
                var m = src.Messages.FirstOrDefault(x => x.Uid == uid);
                if (m is null) continue;
                src.Messages.Remove(m);
                dst.Append(m.Mime, m.Flags);
            }
        }
    }
}

public sealed class FakeFolder(string name, string? specialUse, uint uidValidity)
{
    public string Name { get; } = name;
    public string? SpecialUse { get; } = specialUse;
    public uint UidValidity { get; set; } = uidValidity;
    public uint NextUid { get; set; } = 1;
    public List<FakeMessage> Messages { get; } = [];
    public int Unread => Messages.Count(m => !m.Flags.HasFlag(MessageFlags.Seen));
    public ulong ModSeq => Messages.Count == 0 ? 1 : Messages.Max(m => m.ModSeq);

    public FakeMessage Append(MimeMessage mime, MessageFlags flags)
    {
        var m = new FakeMessage(NextUid++, mime) { Flags = flags };
        Messages.Add(m);
        return m;
    }

    /// <summary>Simulates the server rebuilding the folder: new UIDVALIDITY, renumbered UIDs.</summary>
    public void ResetUids(uint newValidity)
    {
        UidValidity = newValidity;
        var old = Messages.ToList();
        Messages.Clear();
        NextUid = 1;
        foreach (var m in old) Append(m.Mime, m.Flags);
    }
}

public sealed class FakeMessage(uint uid, MimeMessage mime)
{
    public uint Uid { get; } = uid;
    public MimeMessage Mime { get; } = mime;
    private static long s_lastModSeq = 1;
    public ulong ModSeq { get; private set; } = (ulong)Interlocked.Increment(ref s_lastModSeq);
    public MessageFlags Flags
    {
        get;
        set
        {
            field = value;
            ModSeq = (ulong)Interlocked.Increment(ref s_lastModSeq);
        }
    }
    public DateTimeOffset InternalDate { get; } = mime.Date;

    public byte[] Raw()
    {
        using var ms = new MemoryStream();
        Mime.WriteTo(FormatOptions.Default, ms);
        return ms.ToArray();
    }
}
