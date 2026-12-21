using System.Globalization;
using System.Net;
using System.Text;
using AngleSharp.Html.Parser;
using WinUIMail.Core.Model;

namespace WinUIMail.Core.Sending;

public enum ComposeKind { New, Reply, ReplyAll, Forward }

/// <summary>
/// The earlier message shown under a reply or forward. It is added to the sent message as it was (quoted for a
/// reply), so its formatting survives; the person types only above it.
/// </summary>
/// <param name="Header">"On Mon, Dec 21, 2026 at 9:05 AM, Ada &lt;ada@example.com&gt; wrote:" or the forward header.</param>
/// <param name="Html">The earlier message's HTML body, if it had one.</param>
/// <param name="Text">Its plain-text body (or null when only HTML).</param>
/// <param name="IsForward">Forwarded messages are included as-is, not quoted with "&gt;".</param>
public sealed record OriginalMessage(string Header, string? Html, string? Text, bool IsForward);

/// <summary>What the new mail window starts with: who it goes to, the subject, and the message it answers.</summary>
public sealed record ComposeStart
{
    public ComposeKind Kind { get; init; }

    /// <summary>The account it is sent from; for replies, the account the message arrived in.</summary>
    public Guid AccountId { get; init; }

    public IReadOnlyList<EmailAddress> To { get; init; } = [];
    public IReadOnlyList<EmailAddress> Cc { get; init; } = [];
    public string Subject { get; init; } = "";
    public string? InReplyTo { get; init; }
    public IReadOnlyList<string> References { get; init; } = [];

    /// <summary>Moth's id of the message replied to or forwarded (marked answered; its attachments forwarded).</summary>
    public long? OriginalMessageId { get; init; }

    public OriginalMessage? Original { get; init; }

    /// <summary>Bcc of a reopened draft.</summary>
    public IReadOnlyList<EmailAddress> Bcc { get; init; } = [];

    /// <summary>The text of a reopened draft, put back in the editor.</summary>
    public ComposedText? Text { get; init; }

    /// <summary>Attachments of a reopened draft.</summary>
    public IReadOnlyList<OutgoingAttachment> Attachments { get; init; } = [];

    /// <summary>The Message-ID of a reopened draft, kept so saving and sending replace it.</summary>
    public string? MessageId { get; init; }

    public static ComposeStart New(Guid accountId, IReadOnlyList<EmailAddress>? to = null) =>
        new() { Kind = ComposeKind.New, AccountId = accountId, To = to ?? [] };

    /// <summary>
    /// Starts a reply, reply all or forward of <paramref name="original"/>, received in the account whose address is
    /// <paramref name="ownAddress"/> (left out of reply-all recipients).
    /// </summary>
    public static ComposeStart For(ComposeKind kind, Guid accountId, string ownAddress, MessageSummary original,
        MessageBody? body)
    {
        if (kind == ComposeKind.New) return New(accountId);

        var references = original.MessageId is { } id ? new[] { id } : [];
        var start = new ComposeStart
        {
            Kind = kind,
            AccountId = accountId,
            OriginalMessageId = original.Id,
            Subject = kind == ComposeKind.Forward ? Prefix("Fw: ", original.Subject, "fw:", "fwd:") : Prefix("Re: ", original.Subject, "re:"),
            Original = new OriginalMessage(
                kind == ComposeKind.Forward ? ForwardHeader(original) : ReplyHeader(original),
                body?.HtmlBody, body?.TextBody, kind == ComposeKind.Forward),
        };
        if (kind == ComposeKind.Forward) return start;

        start = start with { InReplyTo = original.MessageId, References = references };
        bool IsMe(EmailAddress a) => a.Address.Equals(ownAddress, StringComparison.OrdinalIgnoreCase);
        var fromMe = original.From is { } f && IsMe(f);

        // Replying to something I sent goes back to its recipients, not to me.
        var to = fromMe || original.From is null ? original.To.ToList() : [original.From];
        if (kind == ComposeKind.Reply) return start with { To = Distinct(to.Where(a => !IsMe(a))) };

        if (!fromMe) to.AddRange(original.To);
        var toList = Distinct(to.Where(a => !IsMe(a)));
        var cc = Distinct(original.Cc.Where(a => !IsMe(a) && !toList.Any(t => SameAddress(t, a))));
        return start with { To = toList, Cc = cc };
    }

    private static bool SameAddress(EmailAddress a, EmailAddress b) =>
        a.Address.Equals(b.Address, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<EmailAddress> Distinct(IEnumerable<EmailAddress> list)
    {
        var result = new List<EmailAddress>();
        foreach (var a in list)
            if (!result.Any(r => SameAddress(r, a))) result.Add(a);
        return result;
    }

    /// <summary>"Re: " or "Fw: " in front, unless the subject already starts with one.</summary>
    private static string Prefix(string prefix, string subject, params string[] existing)
    {
        subject = subject.Trim();
        return existing.Any(e => subject.StartsWith(e, StringComparison.OrdinalIgnoreCase)) ? subject : prefix + subject;
    }

    private static string Who(EmailAddress? a) => a is null
        ? "someone"
        : string.IsNullOrWhiteSpace(a.Name) ? a.Address : $"{a.Name} <{a.Address}>";

    private static string When(DateTimeOffset date) =>
        date.ToLocalTime().ToString("ddd, MMM d, yyyy 'at' h:mm tt", CultureInfo.InvariantCulture);

    private static string ReplyHeader(MessageSummary m) => $"On {When(m.Date)}, {Who(m.From)} wrote:";

    private static string ForwardHeader(MessageSummary m)
    {
        var header = new StringBuilder("---------- Forwarded message ----------\n");
        header.Append("From: ").Append(Who(m.From)).Append('\n');
        header.Append("Date: ").Append(When(m.Date)).Append('\n');
        header.Append("Subject: ").Append(m.Subject).Append('\n');
        if (m.To.Count > 0) header.Append("To: ").Append(string.Join(", ", m.To.Select(Who))).Append('\n');
        if (m.Cc.Count > 0) header.Append("Cc: ").Append(string.Join(", ", m.Cc.Select(Who))).Append('\n');
        return header.ToString().TrimEnd('\n');
    }
}

/// <summary>Puts what was typed and the earlier message together into the message that is sent.</summary>
public static class MailComposer
{
    // Markers on the parts Moth writes, so a saved draft can be split back into what was typed and the earlier message.
    internal const string Marker = "data-moth";
    internal const string TextPart = "text";
    internal const string OriginalPart = "original";
    internal const string HeaderPart = "header";
    internal const string BodyPart = "body";
    internal const string KindAttribute = "data-moth-kind";

    public static OutgoingMessage Build(ComposeStart start, ComposedText typed, IReadOnlyList<EmailAddress> to,
        IReadOnlyList<EmailAddress> cc, IReadOnlyList<EmailAddress> bcc, string subject,
        IReadOnlyList<OutgoingAttachment> attachments, string? messageId = null)
    {
        var html = new StringBuilder($"<div {Marker}=\"{TextPart}\">").Append(typed.ToHtml()).Append("</div>");
        var text = new StringBuilder(typed.ToPlainText());
        if (start.Original is { } original) AppendOriginal(original, html, text);

        return new OutgoingMessage
        {
            MessageId = messageId ?? start.MessageId,
            To = to,
            Cc = cc,
            Bcc = bcc,
            Subject = subject.Trim(),
            HtmlBody = $"<html><head><meta charset=\"utf-8\"></head><body>{html}</body></html>",
            TextBody = text.ToString(),
            Attachments = attachments,
            InReplyTo = start.InReplyTo,
            References = start.References,
        };
    }

    private static void AppendOriginal(OriginalMessage original, StringBuilder html, StringBuilder text)
    {
        var header = WebUtility.HtmlEncode(original.Header).Replace("\n", "<br>");
        var originalHtml = original.Html is { } h ? BodyOf(h) : PlainToHtml(original.Text ?? string.Empty);
        html.Append($"\n<div {Marker}=\"{OriginalPart}\" {KindAttribute}=\"{(original.IsForward ? "forward" : "reply")}\"><br>\n");
        html.Append($"<div {Marker}=\"{HeaderPart}\">").Append(header).Append("</div>\n");
        if (original.IsForward)
            html.Append($"<br>\n<div {Marker}=\"{BodyPart}\">").Append(originalHtml).Append("</div>");
        else
            html.Append($"<blockquote {Marker}=\"{BodyPart}\" style=\"margin:0 0 0 0.8ex;border-left:1px solid #ccc;padding-left:1ex\">")
                .Append(originalHtml).Append("</blockquote>");
        html.Append("</div>");

        var originalText = (original.Text ?? (original.Html is { } hh ? TextOf(hh) : string.Empty)).ReplaceLineEndings("\n").TrimEnd();
        text.Append("\r\n").Append(original.Header.Replace("\n", "\r\n")).Append("\r\n");
        if (original.IsForward)
        {
            text.Append("\r\n").Append(originalText.Replace("\n", "\r\n")).Append("\r\n");
        }
        else
        {
            foreach (var line in originalText.Split('\n'))
                text.Append(line.StartsWith('>') ? ">" : "> ").Append(line).Append("\r\n");
        }
    }

    /// <summary>The inside of the earlier message's body, without its scripts and style sheets (which would restyle the reply).</summary>
    private static string BodyOf(string html)
    {
        var document = new HtmlParser().ParseDocument(html);
        foreach (var element in document.QuerySelectorAll("script, style, link, meta, title, base").ToList())
            element.Remove();
        return document.Body?.InnerHtml ?? string.Empty;
    }

    /// <summary>Rough plain text of an HTML-only message: line breaks after blocks and br, whitespace collapsed per line.</summary>
    internal static string TextOf(string html)
    {
        var document = new HtmlParser().ParseDocument(html);
        foreach (var element in document.QuerySelectorAll("script, style").ToList()) element.Remove();
        foreach (var element in document.QuerySelectorAll("br, p, div, li, tr, h1, h2, h3, h4, h5, h6, blockquote").ToList())
            element.Parent?.InsertBefore(document.CreateTextNode("\n"), element.NextSibling);
        var lines = (document.Body?.TextContent ?? string.Empty).Split('\n')
            .Select(l => string.Join(' ', l.Split((char[])[' ', '\t', '\r', '\u00A0'], StringSplitOptions.RemoveEmptyEntries)));
        return System.Text.RegularExpressions.Regex.Replace(string.Join('\n', lines), "\n{3,}", "\n\n").Trim();
    }

    private static string PlainToHtml(string text) =>
        "<div style=\"white-space:pre-wrap\">" + WebUtility.HtmlEncode(text.ReplaceLineEndings("\n")).Replace("\n", "<br>") + "</div>";
}
