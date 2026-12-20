using AngleSharp.Html.Parser;
using MimeKit;
using WinUIMail.Core.Model;
using WinUIMail.Core.Rendering;

namespace WinUIMail.Core.Sending;

/// <summary>Turns a saved draft (from Moth or another mail app) back into a new mail window's starting point.</summary>
public static class Drafts
{
    public static ComposeStart Read(MimeMessage draft, Guid accountId, long? draftLocalId = null)
    {
        var start = new ComposeStart
        {
            AccountId = accountId,
            Kind = ComposeKind.New,
            To = Addresses(draft.To),
            Cc = Addresses(draft.Cc),
            Bcc = Addresses(draft.Bcc),
            Subject = draft.Subject ?? string.Empty,
            MessageId = draft.MessageId,
            InReplyTo = draft.InReplyTo,
            References = draft.References.ToList(),
            Attachments = draft.Attachments.OfType<MimePart>().Where(p => p.Content is not null).Select(ToAttachment).ToList(),
        };
        if (start.InReplyTo is not null) start = start with { Kind = ComposeKind.Reply };

        if (draft.HtmlBody is not { } html)
            return start with { Text = ComposedText.FromPlainText(TrimEnd(draft.TextBody ?? string.Empty)) };

        var document = new HtmlParser().ParseDocument(html);
        var typed = document.QuerySelector($"[{MailComposer.Marker}=\"{MailComposer.TextPart}\"]");
        var original = document.QuerySelector($"[{MailComposer.Marker}=\"{MailComposer.OriginalPart}\"]");
        if (typed is null)
        {
            // Written elsewhere: all of it is editable text.
            return start with { Text = ComposedText.FromDocument(MailHtmlConverter.Convert(html)) };
        }

        start = start with { Text = ComposedText.FromDocument(MailHtmlConverter.Convert(typed.OuterHtml)) };
        if (original is null) return start;

        var isForward = original.GetAttribute(MailComposer.KindAttribute) == "forward";
        var header = original.QuerySelector($"[{MailComposer.Marker}=\"{MailComposer.HeaderPart}\"]");
        var body = original.QuerySelector($"[{MailComposer.Marker}=\"{MailComposer.BodyPart}\"]");
        var headerText = header is null ? string.Empty : HeaderText(header);
        return start with
        {
            Kind = isForward ? ComposeKind.Forward : ComposeKind.Reply,
            Original = new OriginalMessage(headerText, body?.InnerHtml, null, isForward),
        };
    }

    private static string HeaderText(AngleSharp.Dom.IElement header)
    {
        foreach (var br in header.QuerySelectorAll("br").ToList())
            br.Replace(header.Owner!.CreateTextNode("\n"));
        return header.TextContent.Trim();
    }

    private static IReadOnlyList<EmailAddress> Addresses(InternetAddressList list) =>
        list.Mailboxes.Select(m => new EmailAddress(string.IsNullOrWhiteSpace(m.Name) ? null : m.Name, m.Address)).ToList();

    private static OutgoingAttachment ToAttachment(MimePart part)
    {
        using var data = new MemoryStream();
        part.Content!.DecodeTo(data);
        return new OutgoingAttachment(part.FileName ?? "attachment", part.ContentType.MimeType, data.ToArray());
    }

    private static string TrimEnd(string text) => text.ReplaceLineEndings("\n").TrimEnd('\n');
}
