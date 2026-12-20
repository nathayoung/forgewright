namespace WinUIMail.Core.Mail;

/// <summary>Helpers for Message-ID values, as they appear in Message-ID, In-Reply-To and References headers.</summary>
public static class MessageIds
{
    /// <summary>The first id in a header value, without angle brackets or spaces; null when there is none.</summary>
    public static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var all = Parse(value);
        return all.Count > 0 ? all[0] : null;
    }

    /// <summary>Every id in a header value such as "&lt;a@x&gt; &lt;b@y&gt;", in order, without angle brackets.</summary>
    public static IReadOnlyList<string> Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];
        var list = new List<string>();
        var text = value.AsSpan();
        while (true)
        {
            var open = text.IndexOf('<');
            if (open < 0) break;
            var close = text[(open + 1)..].IndexOf('>');
            if (close < 0) break;
            var id = text.Slice(open + 1, close).Trim().ToString();
            if (id.Length > 0) list.Add(id);
            text = text[(open + close + 2)..];
        }

        // No angle brackets at all: a bare id (some servers and old mailers).
        if (list.Count == 0 && value.Trim() is { Length: > 0 } bare && !bare.Contains(' ')) list.Add(bare);
        return list;
    }

    /// <summary>Stores a list of ids in one text column.</summary>
    public static string Join(IEnumerable<string> ids) => string.Join(' ', ids.Select(i => $"<{i}>"));
}
