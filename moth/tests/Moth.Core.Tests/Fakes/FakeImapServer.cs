using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using MimeKit;
using Moth.Core.Model;

namespace Moth.Core.Tests.Fakes;

/// <summary>
/// A small IMAP4rev1 server on loopback, over a <see cref="FakeMailServer"/>, that speaks just
/// enough of the protocol for MailKit's ImapClient: LOGIN, AUTHENTICATE XOAUTH2, LIST, SELECT, UID SEARCH/FETCH/STORE/MOVE/EXPUNGE.
/// Plain text only; used to test <see cref="Sync.MailKitImapSession"/> end to end.
/// </summary>
public sealed partial class FakeImapServer : IAsyncDisposable
{
    private string BaseCapabilities => "IMAP4rev1 UIDPLUS MOVE" + (CondStore ? " CONDSTORE" : "") + (ListStatus ? " LIST-EXTENDED LIST-STATUS" : "");

    /// <summary>Folder states include HIGHESTMODSEQ.</summary>
    public bool CondStore { get; init; }

    /// <summary>LIST can return every folder's state in one go.</summary>
    public bool ListStatus { get; init; }

    /// <summary>A folder STATUS is refused for.</summary>
    public string? NoStatusFor { get; init; }
    private string Capabilities => AccessToken is null ? BaseCapabilities : BaseCapabilities + " SASL-IR AUTH=XOAUTH2";
    private readonly FakeMailServer _mail;
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _acceptLoop;

    public FakeImapServer(FakeMailServer mail)
    {
        _mail = mail;
        _listener.Start();
        _acceptLoop = AcceptLoopAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public List<string> Commands { get; } = [];

    /// <summary>
    /// When set, LIST "%" leaves out parent folders that only exist because something is inside them
    /// (as Gmail did with "[Gmail]"), so only LIST "*" finds what is inside them.
    /// </summary>
    public bool OmitImpliedParents { get; init; }

    /// <summary>How long each command takes, like the trip to a real server and back.</summary>
    public TimeSpan Latency { get; set; }

    /// <summary>When set, the server also offers XOAUTH2 and accepts this access token.</summary>
    public string? AccessToken { get; init; }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _ = Task.Run(() => ServeAsync(client));
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        var stream = client.GetStream();
        var reader = new StreamReader(stream, Encoding.ASCII);
        var conn = new Connection(stream);
        await conn.Line($"* OK [CAPABILITY {Capabilities}] Fake IMAP ready");
        try
        {
            while (await reader.ReadLineAsync(_stop.Token) is { } line)
            {
                lock (Commands) Commands.Add(line);
                if (Latency > TimeSpan.Zero) await Task.Delay(Latency, _stop.Token);
                if (!await HandleAsync(conn, line)) break;
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    private sealed class Connection(Stream stream)
    {
        public FakeFolder? Selected;
        public Task Line(string s) => Write(Encoding.UTF8.GetBytes(s + "\r\n"));
        public async Task Write(byte[] bytes) { await stream.WriteAsync(bytes); await stream.FlushAsync(); }
    }

    private async Task<bool> HandleAsync(Connection c, string line)
    {
        var sp = line.IndexOf(' ');
        var tag = line[..sp];
        var rest = line[(sp + 1)..];
        var args = Tokenize(rest);
        var cmd = args[0].ToUpperInvariant();
        var uid = false;
        if (cmd == "UID") { uid = true; args.RemoveAt(0); cmd = args[0].ToUpperInvariant(); }

        switch (cmd)
        {
            case "CAPABILITY":
                await c.Line($"* CAPABILITY {Capabilities}");
                break;
            case "NOOP":
                break;
            case "LOGIN":
                if (args[1] != _mail.UserName || args[2] != _mail.Password)
                {
                    await c.Line($"{tag} NO [AUTHENTICATIONFAILED] Invalid credentials");
                    return true;
                }
                await c.Line($"{tag} OK [CAPABILITY {Capabilities}] Logged in");
                return true;
            case "AUTHENTICATE" when args[1].Equals("XOAUTH2", StringComparison.OrdinalIgnoreCase) && AccessToken is not null:
                var sasl = Encoding.UTF8.GetString(Convert.FromBase64String(args[2]));
                if (sasl != $"user={_mail.UserName}\u0001auth=Bearer {AccessToken}\u0001\u0001")
                {
                    await c.Line($"{tag} NO [AUTHENTICATIONFAILED] Invalid token");
                    return true;
                }
                await c.Line($"{tag} OK [CAPABILITY {Capabilities}] Authenticated");
                return true;
            case "LOGOUT":
                await c.Line("* BYE Logging out");
                await c.Line($"{tag} OK LOGOUT completed");
                return false;
            case "LIST":
                await ListAsync(c, args[1], args[2], rest.Contains("STATUS", StringComparison.OrdinalIgnoreCase));
                break;
            case "STATUS":
                if (args[1] == NoStatusFor)
                {
                    await c.Line($"{tag} NO Not now");
                    return true;
                }
                await StatusAsync(c, NormalizeInbox(args[1]));
                break;
            case "RENAME":
                if (!_mail.Rename(NormalizeInbox(args[1]), args[2]))
                {
                    await c.Line($"{tag} NO Can't rename");
                    return true;
                }
                break;
            case "SELECT":
            case "EXAMINE":
                if (!_mail.Folders.TryGetValue(NormalizeInbox(args[1]), out var f))
                {
                    await c.Line($"{tag} NO No such folder");
                    return true;
                }
                c.Selected = f;
                await c.Line(@"* FLAGS (\Answered \Flagged \Deleted \Seen \Draft)");
                await c.Line(@"* OK [PERMANENTFLAGS (\Answered \Flagged \Deleted \Seen \Draft)] Flags permitted");
                await c.Line($"* {f.Messages.Count} EXISTS");
                await c.Line("* 0 RECENT");
                await c.Line($"* OK [UIDVALIDITY {f.UidValidity}] UIDs valid");
                await c.Line($"* OK [UIDNEXT {f.NextUid}] Predicted next UID");
                await c.Line($"{tag} OK [{(cmd == "SELECT" ? "READ-WRITE" : "READ-ONLY")}] {cmd} completed");
                return true;
            case "SEARCH" when uid:
                // Only HEADER Message-ID narrows it, and like a real server it matches part of an id.
                var header = args.FindIndex(x => x.Equals("HEADER", StringComparison.OrdinalIgnoreCase));
                var wanted = header >= 0 && args[header + 1].Equals("Message-ID", StringComparison.OrdinalIgnoreCase) ? args[header + 2] : null;
                await c.Line("* SEARCH" + string.Concat(c.Selected!.Messages
                    .Where(m => wanted is null || m.Mime.MessageId?.Contains(wanted, StringComparison.OrdinalIgnoreCase) == true)
                    .Select(m => " " + m.Uid)));
                break;
            case "FETCH" when uid:
                await FetchAsync(c, ParseSet(args[1], c.Selected!), string.Join(' ', args.Skip(2)).ToUpperInvariant());
                break;
            case "STORE" when uid:
                Store(c.Selected!, ParseSet(args[1], c.Selected!), args[2].ToUpperInvariant(), args[3]);
                break;
            case "MOVE" when uid:
            {
                var set = ParseSet(args[1], c.Selected!);
                var seqs = SeqsOf(c.Selected!, set).OrderDescending().ToList();
                _mail.Move(c.Selected!.Name, set, NormalizeInbox(args[2]));
                foreach (var s in seqs) await c.Line($"* {s} EXPUNGE");
                break;
            }
            case "EXPUNGE":
            {
                var f2 = c.Selected!;
                var set = uid ? ParseSet(args[1], f2) : f2.Messages.Select(m => m.Uid).ToHashSet();
                var doomed = f2.Messages.Where(m => set.Contains(m.Uid) && m.Flags.HasFlag(MessageFlags.Deleted)).ToList();
                foreach (var s in SeqsOf(f2, doomed.Select(m => m.Uid).ToHashSet()).OrderDescending())
                    await c.Line($"* {s} EXPUNGE");
                f2.Messages.RemoveAll(doomed.Contains);
                break;
            }
            default:
                await c.Line($"{tag} BAD Unsupported command {cmd}");
                return true;
        }
        await c.Line($"{tag} OK {cmd} completed");
        return true;
    }

    private static string NormalizeInbox(string name) =>
        name.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? "INBOX" : name;

    private Task StatusAsync(Connection c, string name)
    {
        var f = _mail.Folders[name];
        var modSeq = CondStore ? $" HIGHESTMODSEQ {f.ModSeq}" : "";
        return c.Line($"* STATUS {Quote(name)} (MESSAGES {f.Messages.Count} UIDNEXT {f.NextUid} UIDVALIDITY {f.UidValidity} UNSEEN {f.Unread}{modSeq})");
    }

    private async Task ListAsync(Connection c, string reference, string pattern, bool withStatus)
    {
        const char d = FakeMailServer.Delimiter;
        if (pattern.Length == 0)
        {
            await c.Line($"* LIST (\\Noselect) \"{d}\" \"\"");
            return;
        }
        var regex = new Regex("^" + Regex.Escape(reference + pattern).Replace("%", $"[^{d}]*").Replace(@"\*", ".*") + "$",
            RegexOptions.IgnoreCase);

        // Include implied parent folders (e.g. "Work" for "Work/Projects") as \Noselect.
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var n in _mail.Folders.Keys)
        {
            var parts = n.Split(d);
            for (var i = 1; i <= parts.Length; i++) names.Add(string.Join(d, parts[..i]));
        }

        foreach (var n in names.Where(n => regex.IsMatch(n)))
        {
            var attrs = new List<string>();
            var exists = _mail.Folders.TryGetValue(n, out var f);
            if (!exists && OmitImpliedParents) continue;
            if (!exists) attrs.Add(@"\Noselect");
            attrs.Add(names.Any(o => o.StartsWith(n + d, StringComparison.Ordinal)) ? @"\HasChildren" : @"\HasNoChildren");
            if (f?.SpecialUse is { } use) attrs.Add(use);
            await c.Line($"* LIST ({string.Join(' ', attrs)}) \"{d}\" {Quote(n)}");
            if (withStatus && exists) await StatusAsync(c, n);
        }
    }

    private static IEnumerable<int> SeqsOf(FakeFolder f, IReadOnlySet<uint> uids) =>
        f.Messages.Select((m, i) => (m, i)).Where(x => uids.Contains(x.m.Uid)).Select(x => x.i + 1);

    private static void Store(FakeFolder f, IReadOnlySet<uint> set, string op, string flagList)
    {
        var flags = ParseFlags(flagList);
        foreach (var m in f.Messages.Where(m => set.Contains(m.Uid)))
            m.Flags = op.StartsWith('+') ? m.Flags | flags : op.StartsWith('-') ? m.Flags & ~flags : flags;
    }

    private static async Task FetchAsync(Connection c, IReadOnlySet<uint> set, string items)
    {
        var f = c.Selected!;
        for (var i = 0; i < f.Messages.Count; i++)
        {
            var m = f.Messages[i];
            if (!set.Contains(m.Uid)) continue;
            var parts = new List<string> { $"UID {m.Uid}" };
            if (items.Contains("FLAGS")) parts.Add($"FLAGS ({FormatFlags(m.Flags)})");
            if (items.Contains("INTERNALDATE"))
                parts.Add($"INTERNALDATE \"{m.InternalDate.ToString("dd-MMM-yyyy HH:mm:ss +0000", CultureInfo.InvariantCulture)}\"");
            if (items.Contains("RFC822.SIZE")) parts.Add($"RFC822.SIZE {m.Raw().Length}");
            if (items.Contains("ENVELOPE")) parts.Add($"ENVELOPE {Envelope(m.Mime)}");
            if (items.Contains("BODYSTRUCTURE")) parts.Add($"BODYSTRUCTURE {BodyStructure(m.Mime.Body!)}");

            if (items.Contains("BODY.PEEK[]") || items.Contains("BODY[]"))
            {
                var raw = m.Raw();
                var head = Encoding.UTF8.GetBytes($"* {i + 1} FETCH ({string.Join(' ', parts)} BODY[] {{{raw.Length}}}\r\n");
                await c.Write([.. head, .. raw, .. ")\r\n"u8.ToArray()]);
            }
            else if (PartsPattern().Matches(items) is { Count: > 0 } wanted)
            {
                // Single parts of the message: "BODY.PEEK[2.MIME] BODY.PEEK[2]".
                var data = new List<byte>(Encoding.UTF8.GetBytes($"* {i + 1} FETCH ({string.Join(' ', parts)}"));
                foreach (Match part in wanted)
                {
                    var bytes = PartBytes(m.Mime.Body!, part.Groups[1].Value, part.Groups[2].Success);
                    data.AddRange(Encoding.UTF8.GetBytes($" BODY[{part.Groups[1].Value}{part.Groups[2].Value}] {{{bytes.Length}}}\r\n"));
                    data.AddRange(bytes);
                }
                data.AddRange(")\r\n"u8.ToArray());
                await c.Write([.. data]);
            }
            else
            {
                await c.Line($"* {i + 1} FETCH ({string.Join(' ', parts)})");
            }
        }
    }

    [GeneratedRegex(@"BODY\.PEEK\[([0-9.]*[0-9])(\.MIME)?\]")]
    private static partial Regex PartsPattern();

    /// <summary>The headers or the content of part "2" or "2.1", still encoded.</summary>
    private static byte[] PartBytes(MimeEntity body, string number, bool headers)
    {
        foreach (var n in number.Split('.')) body = ((Multipart)body)[int.Parse(n, CultureInfo.InvariantCulture) - 1];
        using var ms = new MemoryStream();
        if (headers) body.Headers.WriteTo(ms);
        else body.WriteTo(ms, contentOnly: true);
        return ms.ToArray();
    }

    // ------------------------------------------------------------- formatting

    private static string Quote(string? s) =>
        s is null ? "NIL" : "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string FormatFlags(MessageFlags f)
    {
        var l = new List<string>();
        if (f.HasFlag(MessageFlags.Seen)) l.Add(@"\Seen");
        if (f.HasFlag(MessageFlags.Answered)) l.Add(@"\Answered");
        if (f.HasFlag(MessageFlags.Flagged)) l.Add(@"\Flagged");
        if (f.HasFlag(MessageFlags.Deleted)) l.Add(@"\Deleted");
        if (f.HasFlag(MessageFlags.Draft)) l.Add(@"\Draft");
        return string.Join(' ', l);
    }

    private static MessageFlags ParseFlags(string list)
    {
        var r = MessageFlags.None;
        foreach (var t in list.Trim('(', ')').Split(' ', StringSplitOptions.RemoveEmptyEntries))
            r |= t.ToUpperInvariant() switch
            {
                @"\SEEN" => MessageFlags.Seen,
                @"\ANSWERED" => MessageFlags.Answered,
                @"\FLAGGED" => MessageFlags.Flagged,
                @"\DELETED" => MessageFlags.Deleted,
                @"\DRAFT" => MessageFlags.Draft,
                _ => MessageFlags.None,
            };
        return r;
    }

    private static string Addresses(InternetAddressList list)
    {
        var boxes = list.Mailboxes.ToList();
        if (boxes.Count == 0) return "NIL";
        return "(" + string.Concat(boxes.Select(b =>
        {
            var at = b.Address.LastIndexOf('@');
            return $"({Quote(string.IsNullOrEmpty(b.Name) ? null : b.Name)} NIL {Quote(b.Address[..at])} {Quote(b.Address[(at + 1)..])})";
        })) + ")";
    }

    private static string Envelope(MimeMessage m) =>
        "(" + string.Join(' ',
            Quote(m.Date.ToString("ddd, dd MMM yyyy HH:mm:ss zzz", CultureInfo.InvariantCulture).Remove(29, 1)),
            Quote(m.Subject),
            Addresses(m.From), Addresses(m.Sender is null ? m.From : [m.Sender]), Addresses(m.ReplyTo.Count > 0 ? m.ReplyTo : m.From),
            Addresses(m.To), Addresses(m.Cc), Addresses(m.Bcc),
            Quote(m.InReplyTo is null ? null : $"<{m.InReplyTo}>"),
            Quote(m.MessageId is null ? null : $"<{m.MessageId}>")) + ")";

    private static string Params(ContentType ct)
    {
        var ps = ct.Parameters.ToList();
        return ps.Count == 0 ? "NIL" : "(" + string.Join(' ', ps.Select(p => $"{Quote(p.Name.ToUpperInvariant())} {Quote(p.Value)}")) + ")";
    }

    private static string Disposition(ContentDisposition? d) =>
        d is null ? "NIL"
            : $"({Quote(d.Disposition.ToUpperInvariant())} " +
              (d.Parameters.Count == 0 ? "NIL" : "(" + string.Join(' ', d.Parameters.Select(p => $"{Quote(p.Name.ToUpperInvariant())} {Quote(p.Value)}")) + ")") + ")";

    private static string BodyStructure(MimeEntity entity)
    {
        if (entity is Multipart mp)
            return "(" + string.Concat(mp.Select(BodyStructure)) + $" {Quote(mp.ContentType.MediaSubtype.ToUpperInvariant())} {Params(mp.ContentType)} NIL NIL NIL)";

        var part = (MimePart)entity;
        using var ms = new MemoryStream();
        part.Content?.WriteTo(ms);
        var size = ms.Length;
        var type = part.ContentType;
        var encoding = part.ContentTransferEncoding switch
        {
            ContentEncoding.Base64 => "BASE64",
            ContentEncoding.QuotedPrintable => "QUOTED-PRINTABLE",
            ContentEncoding.EightBit => "8BIT",
            _ => "7BIT",
        };
        var basic = $"{Quote(type.MediaType.ToUpperInvariant())} {Quote(type.MediaSubtype.ToUpperInvariant())} {Params(type)} NIL NIL {Quote(encoding)} {size}";
        var lines = type.IsMimeType("text", "*") ? $" {Encoding.UTF8.GetString(ms.ToArray()).Count(ch => ch == '\n')}" : "";
        return $"({basic}{lines} NIL {Disposition(part.ContentDisposition)} NIL NIL)";
    }

    // ---------------------------------------------------------------- parsing

    private static IReadOnlySet<uint> ParseSet(string text, FakeFolder f)
    {
        var max = f.Messages.Count == 0 ? 0u : f.Messages.Max(m => m.Uid);
        var result = new HashSet<uint>();
        foreach (var piece in text.Split(','))
        {
            var ends = piece.Split(':').Select(x => x == "*" ? max : uint.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            var (lo, hi) = ends.Length == 1 ? (ends[0], ends[0]) : (Math.Min(ends[0], ends[1]), Math.Max(ends[0], ends[1]));
            foreach (var m in f.Messages) if (m.Uid >= lo && m.Uid <= hi) result.Add(m.Uid);
        }
        return result;
    }

    /// <summary>Splits on spaces, keeping "quoted strings" (unquoted) and (parenthesized lists) as single tokens.</summary>
    private static List<string> Tokenize(string s)
    {
        var tokens = new List<string>();
        var i = 0;
        while (i < s.Length)
        {
            if (s[i] == ' ') { i++; continue; }
            if (s[i] == '"')
            {
                var sb = new StringBuilder();
                for (i++; i < s.Length && s[i] != '"'; i++)
                {
                    if (s[i] == '\\') i++;
                    sb.Append(s[i]);
                }
                i++;
                tokens.Add(sb.ToString());
            }
            else if (s[i] == '(')
            {
                var depth = 0;
                var start = i;
                do
                {
                    if (s[i] == '(') depth++;
                    else if (s[i] == ')') depth--;
                    i++;
                } while (i < s.Length && depth > 0);
                tokens.Add(s[start..i]);
            }
            else
            {
                var start = i;
                while (i < s.Length && s[i] != ' ') i++;
                tokens.Add(s[start..i]);
            }
        }
        return tokens;
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        await _acceptLoop;
        _stop.Dispose();
    }
}
