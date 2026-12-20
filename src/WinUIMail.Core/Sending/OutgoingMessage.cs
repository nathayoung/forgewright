using MimeKit;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Model;

namespace WinUIMail.Core.Sending;

public sealed record OutgoingAttachment(string FileName, string ContentType, byte[] Content);

/// <summary>A message being composed.</summary>
public sealed record OutgoingMessage
{
    public IReadOnlyList<EmailAddress> To { get; init; } = [];
    public IReadOnlyList<EmailAddress> Cc { get; init; } = [];
    public IReadOnlyList<EmailAddress> Bcc { get; init; } = [];
    public string Subject { get; init; } = "";
    public string? TextBody { get; init; }
    public string? HtmlBody { get; init; }
    public IReadOnlyList<OutgoingAttachment> Attachments { get; init; } = [];

    /// <summary>Message-ID of the message being replied to, without angle brackets.</summary>
    public string? InReplyTo { get; init; }
    public IReadOnlyList<string> References { get; init; } = [];

    /// <summary>Builds the MIME message sent from <paramref name="account"/>.</summary>
    public MimeMessage ToMimeMessage(MailAccount account, TimeProvider? clock = null)
    {
        if (To.Count + Cc.Count + Bcc.Count == 0)
            throw new InvalidOperationException("A message needs at least one recipient.");

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(account.DisplayName, account.EmailAddress));
        message.To.AddRange(To.Select(ToMailbox));
        message.Cc.AddRange(Cc.Select(ToMailbox));
        message.Bcc.AddRange(Bcc.Select(ToMailbox));
        message.Subject = Subject;
        message.Date = (clock ?? TimeProvider.System).GetLocalNow();
        message.MessageId = MimeKit.Utils.MimeUtils.GenerateMessageId(DomainOf(account.EmailAddress));
        if (InReplyTo is not null) message.InReplyTo = InReplyTo;
        foreach (var r in References) message.References.Add(r);

        var builder = new BodyBuilder { TextBody = TextBody, HtmlBody = HtmlBody };
        foreach (var a in Attachments)
            builder.Attachments.Add(a.FileName, a.Content, ContentType.Parse(a.ContentType));
        message.Body = builder.ToMessageBody();
        return message;
    }

    private static MailboxAddress ToMailbox(EmailAddress a) => new(a.Name ?? "", a.Address);

    private static string DomainOf(string email) => email[(email.LastIndexOf('@') + 1)..];
}
