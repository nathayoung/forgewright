using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Moth.Core;
using Moth.Core.Accounts;
using Moth.Core.Mail;
using Moth.Core.Model;

namespace Moth.ViewModels;

// The cards above an open message: Unsubscribe, a meeting invitation, and its attachments (see MailPage.MessageCards.cs).
public sealed partial class MailListViewModel
{
    /// <summary>The open message's mailing list, when it says how to unsubscribe.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUnsubscribe))]
    public partial UnsubscribeInfo? Unsubscribe { get; set; }

    public bool CanUnsubscribe => Unsubscribe is not null;

    /// <summary>The meeting invitation in the open message, if any.</summary>
    [ObservableProperty]
    public partial CalendarInvite? Invite { get; set; }

    /// <summary>What happened after answering the invitation, such as "You accepted."</summary>
    [ObservableProperty]
    public partial string InviteStatus { get; set; } = string.Empty;

    /// <summary>The open message's attachments, in order (the index is what <see cref="MailService.GetAttachmentAsync"/> takes).</summary>
    public ObservableCollection<AttachmentInfo> Attachments { get; } = [];

    /// <summary>Unsubscribes from the open message's mailing list. Returns a web page to open when the list only has one.</summary>
    public async Task<UnsubscribeResult?> UnsubscribeAsync()
    {
        if (ReadingMessage is not { } message) return null;
        ErrorMessage = null;
        try
        {
            return await mail.UnsubscribeAsync(message.Id);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Couldn't unsubscribe. {MailErrorMessages.Describe(ex)}";
            return null;
        }
    }

    /// <summary>
    /// Answers the open invitation. When the account's calendar is connected in Moth and has the event, the answer goes
    /// through the calendar (as in Outlook or Google Calendar); otherwise Moth emails the answer to the organizer.
    /// </summary>
    public async Task RespondToInviteAsync(InviteResponse response)
    {
        if (ReadingMessage is not { } message || Invite is not { } invite) return;
        ErrorMessage = null;
        InviteStatus = "Sending your answer\u2026";
        try
        {
            var folder = await mail.Store.GetFolderAsync(message.FolderId);
            var account = folder is null ? null : (await mail.GetAccountsAsync()).FirstOrDefault(a => a.Id == folder.AccountId);
            var answered = false;
            if (account is not null && calendar.Supports(account) &&
                await FindCalendarEventAsync(account.Id, invite) is { } existing)
            {
                await calendar.RespondAsync(account, existing, response switch
                {
                    InviteResponse.Accept => Core.Calendar.EventResponse.Accepted,
                    InviteResponse.Tentative => Core.Calendar.EventResponse.Tentative,
                    _ => Core.Calendar.EventResponse.Declined,
                });
                answered = true;
            }

            if (!answered) await mail.RespondToInviteAsync(message.Id, response);
            InviteStatus = response switch
            {
                InviteResponse.Accept => "You accepted. The organizer has been told.",
                InviteResponse.Tentative => "You said maybe. The organizer has been told.",
                _ => "You declined. The organizer has been told.",
            };
        }
        catch (Exception ex)
        {
            InviteStatus = string.Empty;
            ErrorMessage = $"Couldn't answer the invitation. {MailErrorMessages.Describe(ex)}";
        }
    }

    /// <summary>The event in the account's calendar copy that this invitation is for (same title and start).</summary>
    private async Task<Core.Calendar.CalendarEvent?> FindCalendarEventAsync(Guid accountId, CalendarInvite invite)
    {
        var calendars = (await calendar.GetCalendarsAsync()).Where(c => c.AccountId == accountId).Select(c => c.Id).ToHashSet();
        if (calendars.Count == 0) return null;
        var events = await calendar.Store.GetEventsAsync(invite.StartUtc.AddHours(-1), invite.EndUtc.AddHours(1), visibleOnly: false);
        return events.FirstOrDefault(e => calendars.Contains(e.CalendarId) &&
                                          string.Equals(e.Title.Trim(), invite.Title.Trim(), StringComparison.CurrentCultureIgnoreCase) &&
                                          Math.Abs((e.StartUtc - invite.StartUtc).TotalMinutes) < 1);
    }

    /// <summary>Downloads one attachment of the open message. Null (and a message shown) if it failed.</summary>
    public async Task<AttachmentData?> GetAttachmentAsync(int index)
    {
        if (ReadingMessage is not { } message) return null;
        ErrorMessage = null;
        try
        {
            return await mail.GetAttachmentAsync(message.Id, index);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Couldn't download the attachment. {MailErrorMessages.Describe(ex)}";
            return null;
        }
    }
}
