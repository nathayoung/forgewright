namespace WinUIMail.Core.Mail;

/// <summary>
/// How a mailing list says to unsubscribe, from its List-Unsubscribe header (RFC 2369) and, for one-click
/// unsubscribe, its List-Unsubscribe-Post header (RFC 8058).
/// </summary>
public sealed record UnsubscribeInfo
{
    /// <summary>A web address to unsubscribe at (https only; plain http is ignored).</summary>
    public Uri? WebLink { get; init; }

    /// <summary>An address to send an unsubscribe email to, with its subject and body if the link gave them.</summary>
    public string? MailTo { get; init; }

    public string? MailSubject { get; init; }

    public string? MailBody { get; init; }

    /// <summary>True when the list accepts one-click unsubscribe: a POST to <see cref="WebLink"/>, no web page to visit.</summary>
    public bool OneClick { get; init; }

    /// <summary>What Moth will do: "one-click" when no page or mail is needed.</summary>
    public UnsubscribeMethod Method =>
        OneClick && WebLink is not null ? UnsubscribeMethod.OneClick
        : MailTo is not null ? UnsubscribeMethod.Email
        : WebLink is not null ? UnsubscribeMethod.WebPage
        : UnsubscribeMethod.None;

    /// <summary>Reads the headers; null when they don't give a usable way to unsubscribe.</summary>
    public static UnsubscribeInfo? Parse(string? listUnsubscribe, string? listUnsubscribePost)
    {
        if (string.IsNullOrWhiteSpace(listUnsubscribe)) return null;
        Uri? web = null;
        string? mailTo = null, subject = null, body = null;
        foreach (var raw in Entries(listUnsubscribe))
        {
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) continue;
            if (uri.Scheme == Uri.UriSchemeHttps && web is null)
            {
                web = uri;
            }
            else if (uri.Scheme == Uri.UriSchemeMailto && mailTo is null)
            {
                var (to, s, b) = ParseMailTo(raw);
                if (to.Contains('@')) (mailTo, subject, body) = (to, s, b);
            }
        }

        if (web is null && mailTo is null) return null;
        var oneClick = web is not null && listUnsubscribePost is { } post &&
                       post.Replace(" ", "").Contains("List-Unsubscribe=One-Click", StringComparison.OrdinalIgnoreCase);
        return new UnsubscribeInfo { WebLink = web, MailTo = mailTo, MailSubject = subject, MailBody = body, OneClick = oneClick };
    }

    /// <summary>The bracketed entries of the header, such as "&lt;https://...&gt;, &lt;mailto:...&gt;".</summary>
    private static IEnumerable<string> Entries(string header)
    {
        var text = header.Replace("\r", "").Replace("\n", "");
        var at = 0;
        while (true)
        {
            var open = text.IndexOf('<', at);
            if (open < 0) yield break;
            var close = text.IndexOf('>', open + 1);
            if (close < 0) yield break;
            yield return text[(open + 1)..close].Trim().Replace(" ", "");
            at = close + 1;
        }
    }

    private static (string To, string? Subject, string? Body) ParseMailTo(string mailto)
    {
        var rest = mailto["mailto:".Length..];
        var q = rest.IndexOf('?');
        var to = Uri.UnescapeDataString(q < 0 ? rest : rest[..q]);
        string? subject = null, body = null;
        if (q >= 0)
        {
            foreach (var pair in rest[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                if (eq <= 0) continue;
                var key = pair[..eq];
                var value = Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
                if (key.Equals("subject", StringComparison.OrdinalIgnoreCase)) subject = value;
                else if (key.Equals("body", StringComparison.OrdinalIgnoreCase)) body = value;
            }
        }

        return (to, subject, body);
    }

    /// <summary>Stores the info in one text column (lines of key=value).</summary>
    public string Encode() => string.Join('\n', new[]
    {
        WebLink is null ? null : "web=" + WebLink.AbsoluteUri,
        MailTo is null ? null : "mailto=" + MailTo,
        MailSubject is null ? null : "subject=" + Uri.EscapeDataString(MailSubject),
        MailBody is null ? null : "body=" + Uri.EscapeDataString(MailBody),
        OneClick ? "oneclick=1" : null,
    }.OfType<string>());

    public static UnsubscribeInfo? Decode(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var info = new UnsubscribeInfo();
        foreach (var line in text.Split('\n'))
        {
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var value = line[(eq + 1)..];
            info = line[..eq] switch
            {
                "web" when Uri.TryCreate(value, UriKind.Absolute, out var u) => info with { WebLink = u },
                "mailto" => info with { MailTo = value },
                "subject" => info with { MailSubject = Uri.UnescapeDataString(value) },
                "body" => info with { MailBody = Uri.UnescapeDataString(value) },
                "oneclick" => info with { OneClick = value == "1" },
                _ => info,
            };
        }

        return info.WebLink is null && info.MailTo is null ? null : info;
    }
}

public enum UnsubscribeMethod
{
    None,
    /// <summary>Moth asks the list's server directly; nothing opens.</summary>
    OneClick,
    /// <summary>Moth sends the list an unsubscribe email from your account.</summary>
    Email,
    /// <summary>The list only offers a web page; it opens in your browser.</summary>
    WebPage,
}
