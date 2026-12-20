using WinUIMail.Core.Model;

namespace WinUIMail.Core.Mail;

/// <summary>Messages that belong together: an email and the replies and forwards that followed it.</summary>
public sealed class Conversation
{
    internal Conversation(IReadOnlyList<MessageSummary> messages) => Messages = messages;

    /// <summary>The messages, newest first.</summary>
    public IReadOnlyList<MessageSummary> Messages { get; }

    /// <summary>The newest message: the one the list shows.</summary>
    public MessageSummary Latest => Messages[0];

    public int Count => Messages.Count;

    public int UnreadCount => Messages.Count(m => !m.IsRead);

    public bool IsFlagged => Messages.Any(m => m.IsFlagged);

    public bool HasAttachments => Messages.Any(m => m.HasAttachments);

    /// <summary>The different senders, newest first, such as "Ann, Bob".</summary>
    public IReadOnlyList<string> Senders => Messages
        .Select(m => m.From is { Name: { Length: > 0 } name } ? name : m.From?.Address ?? "")
        .Where(n => n.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();
}

/// <summary>
/// Groups messages into conversations the way Gmail and Outlook do: replies are joined to what they answer by the
/// Message-ID, In-Reply-To and References headers; messages without those headers fall back to the subject (with
/// "Re:", "Fwd:" and the like taken off), so a reply from a mailer that drops the headers still lands in its thread.
/// </summary>
public static class Conversations
{
    /// <summary>Conversations, newest activity first. Each message is in exactly one.</summary>
    public static IReadOnlyList<Conversation> Group(IEnumerable<MessageSummary> messages)
    {
        var list = messages.ToList();
        var parent = Enumerable.Range(0, list.Count).ToArray();

        int Find(int i)
        {
            while (parent[i] != i) i = parent[i] = parent[parent[i]];
            return i;
        }

        void Union(int a, int b)
        {
            a = Find(a);
            b = Find(b);
            if (a != b) parent[Math.Max(a, b)] = Math.Min(a, b);
        }

        // 1. By headers: messages that share any Message-ID (their own or one they refer to) are one conversation.
        var byId = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < list.Count; i++)
        {
            foreach (var id in IdsOf(list[i]))
            {
                if (byId.TryGetValue(id, out var other)) Union(i, other);
                else byId[id] = i;
            }
        }

        // 2. By subject, for replies whose headers don't link them: a reply joins the latest earlier message with the
        //    same subject. Two messages with the same subject and no reply between them (newsletters) stay apart.
        var lastBySubject = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in Enumerable.Range(0, list.Count).OrderBy(i => list[i].Date).ThenBy(i => list[i].Uid))
        {
            var key = Subjects.Normalize(list[i].Subject);
            if (key.Length == 0) continue;
            if (lastBySubject.TryGetValue(key, out var earlier) && Subjects.IsReplyOrForward(list[i].Subject)) Union(i, earlier);
            lastBySubject[key] = i;
        }

        return list
            .Select((m, i) => (m, root: Find(i)))
            .GroupBy(x => x.root)
            .Select(g => new Conversation(g.Select(x => x.m).OrderByDescending(m => m.Date).ThenByDescending(m => m.Uid).ToList()))
            .OrderByDescending(c => c.Latest.Date)
            .ToList();
    }

    /// <summary>The message's own Message-ID and every id it refers to.</summary>
    public static IEnumerable<string> IdsOf(MessageSummary m)
    {
        if (m.MessageId is { Length: > 0 } own) yield return own;
        if (m.InReplyTo is { Length: > 0 } parent) yield return parent;
        foreach (var r in m.References) yield return r;
    }
}

/// <summary>Subject lines without the "Re:" and "Fwd:" that replies and forwards add.</summary>
public static class Subjects
{
    private static readonly string[] Prefixes =
    [
        "re", "fw", "fwd", "aw", "wg", "sv", "vs", "antw", "doorst", "tr", "rif", "r", "i", "enc", "res", "odp", "ynt", "atb",
    ];

    /// <summary>The subject without reply and forward prefixes (also "[list]" tags and "Re[2]:"), trimmed.</summary>
    public static string Normalize(string? subject)
    {
        var s = (subject ?? "").Trim();
        while (true)
        {
            var before = s;
            if (s.StartsWith('['))
            {
                // A mailing list tag such as "[team]" at the front.
                var close = s.IndexOf(']');
                if (close > 0 && close < 40) s = s[(close + 1)..].TrimStart();
            }

            var colon = s.IndexOf(':');
            if (colon is > 0 and < 12)
            {
                var head = s[..colon].Trim();
                // "Re[2]" and "Re(2)" count as "Re".
                var bracket = head.IndexOfAny(['[', '(']);
                if (bracket > 0) head = head[..bracket];
                if (Prefixes.Contains(head, StringComparer.OrdinalIgnoreCase)) s = s[(colon + 1)..].TrimStart();
            }

            if (s == before) break;
        }

        return string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>True when the subject starts with a reply or forward prefix.</summary>
    public static bool IsReplyOrForward(string? subject)
    {
        var s = (subject ?? "").TrimStart();
        if (s.StartsWith('[') && s.IndexOf(']') is var close and > 0) s = s[(close + 1)..].TrimStart();
        var colon = s.IndexOf(':');
        if (colon is <= 0 or >= 12) return false;
        var head = s[..colon].Trim();
        var bracket = head.IndexOfAny(['[', '(']);
        if (bracket > 0) head = head[..bracket];
        return Prefixes.Contains(head, StringComparer.OrdinalIgnoreCase);
    }
}
