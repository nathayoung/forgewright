using MimeKit;
using WinUIMail.Core.Mail;

namespace WinUIMail.Core;

// Meeting invitations: answering yes, maybe or no.
public sealed partial class MailService
{
    /// <summary>
    /// Answers the meeting invitation in a message by email (an iCalendar REPLY to the organizer, which updates their
    /// calendar), from the account it arrived in. Returns the invitation answered.
    /// </summary>
    public async Task<CalendarInvite> RespondToInviteAsync(long messageId, InviteResponse response, CancellationToken ct = default)
    {
        var body = await GetBodyAsync(messageId, ct).ConfigureAwait(false);
        var invite = CalendarInvite.Parse(body.InviteIcs)
                     ?? throw new InvalidOperationException("This message has no invitation to answer.");
        if (!invite.WantsAnswer || invite.OrganizerEmail is null)
            throw new InvalidOperationException("This invitation doesn't ask for an answer.");
        var (_, _, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);

        // Answer as whichever invited address is this account's (aliases), else the account's own.
        var me = invite.AttendeeEmails.FirstOrDefault(a => a.Equals(account.EmailAddress, StringComparison.OrdinalIgnoreCase))
                 ?? account.EmailAddress;
        var ics = invite.BuildReply(me, account.DisplayName, response, _clock.GetUtcNow());
        var verb = response switch
        {
            InviteResponse.Accept => "accepted",
            InviteResponse.Tentative => "tentatively accepted",
            _ => "declined",
        };

        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(account.DisplayName, me));
        mime.To.Add(new MailboxAddress(invite.OrganizerName ?? "", invite.OrganizerEmail));
        mime.Subject = invite.ReplySubject(response);
        mime.Date = _clock.GetLocalNow();
        var calendarPart = new TextPart("calendar") { Text = ics };
        calendarPart.ContentType.Parameters.Add("method", "REPLY");
        calendarPart.ContentType.Charset = "utf-8";
        mime.Body = new MultipartAlternative
        {
            new TextPart("plain") { Text = $"{account.DisplayName} has {verb} this invitation." },
            calendarPart,
        };

        var credential = await GetCredentialAsync(account, ct).ConfigureAwait(false);
        await _sender.SendAsync(account, credential, mime, ct).ConfigureAwait(false);
        return invite;
    }
}
