using CommunityToolkit.Mvvm.ComponentModel;
using Moth.Core.Accounts;
using Moth.Core.Appearance;
using Moth.Core.Mail;
using Moth.Models;

namespace Moth.ViewModels;

// The open message in the reading pane: its text, pictures, light or dark, and marking it read.
public sealed partial class MailListViewModel
{
    private CancellationTokenSource? _bodyLoad;

    /// <summary>Set to "when I move to another message": the open unread message, marked read once the person leaves it.</summary>
    private MessageItem? _markReadOnLeave;

    [ObservableProperty]
    public partial bool IsLoadingBody { get; set; }

    /// <summary>Plain-text body, shown when the message has no HTML part.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowText))]
    public partial string? BodyText { get; set; }

    /// <summary>HTML body. The page shows it in a locked-down web view.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowHtml))]
    [NotifyPropertyChangedFor(nameof(ShowText))]
    public partial string? BodyHtml { get; set; }

    public bool ShowHtml => BodyHtml is not null;

    public bool ShowText => BodyHtml is null;

    /// <summary>The person allowed the open message's pictures to load from the sender's server.</summary>
    [ObservableProperty]
    public partial bool ImagesAllowed { get; set; }

    /// <summary>Light or dark for the open message alone; the next message sets it when it has loaded.</summary>
    [ObservableProperty]
    public partial MessageTheme MessageTheme { get; set; }

    /// <summary>"Show in light" and "Show in dark": just the open message, remembered.</summary>
    public async Task SetMessageThemeAsync(MessageTheme theme)
    {
        if (ReadingMessage is not { } message) return;
        try
        {
            await mail.SetMessageThemeAsync(message.Id, theme);
            if (ReadingMessage?.Id == message.Id) MessageTheme = theme;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Couldn't change this message's colors. {MailErrorMessages.Describe(ex)}";
        }
    }

    /// <summary>"Show pictures" and "Block again" above the open message: just that message, remembered.</summary>
    public async Task SetImagesAllowedAsync(bool allowed)
    {
        if (ReadingMessage is not { } message) return;
        try
        {
            await mail.SetImagesAllowedAsync(message.Id, allowed);
            if (ReadingMessage?.Id == message.Id) ImagesAllowed = allowed;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Couldn't change this message's pictures. {MailErrorMessages.Describe(ex)}";
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAttachmentNames))]
    public partial string AttachmentNames { get; set; } = string.Empty;

    public bool HasAttachmentNames => AttachmentNames.Length > 0;

    /// <summary>
    /// The message shown in the reading pane: the selected row's message, or another message of its conversation
    /// picked from the list above the text. Reply, forward and Save as act on it; Delete and Archive act on the row.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDraftOpen))]
    public partial MessageItem? ReadingMessage { get; set; }

    private void ShowReading(MessageItem? message)
    {
        if (_markReadOnLeave is { } left && left.Id != message?.Id)
        {
            _markReadOnLeave = null;
            _ = SetReadAsync(Current(left), true);
        }

        ReadingMessage = message;
        _ = LoadBodyAsync(message);
    }

    /// <summary>Raised after the open message's body (and its extras: attachments, invitation, unsubscribe) is in.</summary>
    public event EventHandler? BodyLoaded;

    private async Task LoadBodyAsync(MessageItem? message)
    {
        _bodyLoad?.Cancel();
        _markedByHand = null;
        BodyText = null;
        BodyHtml = null;
        ImagesAllowed = false;
        AttachmentNames = string.Empty;
        Attachments.Clear();
        Unsubscribe = null;
        Invite = null;
        InviteStatus = string.Empty;
        if (message is null)
        {
            MessageTheme = MessageTheme.App;
            IsLoadingBody = false;
            BodyLoaded?.Invoke(this, EventArgs.Empty);
            return;
        }

        var cts = _bodyLoad = new CancellationTokenSource();
        IsLoadingBody = true;
        try
        {
            if (WhenBackAsync([message]) is { IsCompleted: false } back)
            {
                // Undo is still bringing it back, under a new id.
                await back;
                if (cts.IsCancellationRequested) return;
                if (Messages.SelectMany(m => m.Members).FirstOrDefault(m => m.FolderId == message.FolderId &&
                        m.MessageId == message.Summary.MessageId) is { } current && current.Id != message.Id)
                    message.Update(current);
            }

            // Downloads the body if that wasn't done ahead; after that it comes from the cache.
            var body = await mail.GetBodyAsync(message.Id, cts.Token);
            var imagesAllowed = body.HtmlBody is not null && await mail.GetImagesAllowedAsync(message.Id, cts.Token);
            var theme = await mail.GetMessageThemeAsync(message.Id, cts.Token);
            if (cts.IsCancellationRequested) return;

            MessageTheme = theme;
            ImagesAllowed = imagesAllowed;
            BodyHtml = body.HtmlBody;
            BodyText = body.TextBody ?? (body.HtmlBody is null ? "(This message has no text.)" : null);
            AttachmentNames = string.Join(", ", body.Attachments.Select(a => a.FileName));
            foreach (var a in body.Attachments) Attachments.Add(a);
            Unsubscribe = body.Unsubscribe;
            Invite = CalendarInvite.Parse(body.InviteIcs);
            if (await mail.Store.GetMessageAsync(message.Id) is { Preview: { } preview })
            {
                message.Preview = Core.Sync.Previews.Clean(preview);
            }

            BodyLoaded?.Invoke(this, EventArgs.Empty);

            // Marked read as chosen in Settings > Reading.
            if (!message.IsRead)
            {
                switch (settings.MarkRead)
                {
                    case MarkReadMode.WhenOpened:
                        _ = SetReadAsync(message, true); // the message is open already: don't wait for the server
                        break;
                    case MarkReadMode.AfterDelay:
                        _ = MarkReadLaterAsync(message, cts.Token);
                        break;
                    case MarkReadMode.WhenLeaving:
                        _markReadOnLeave = message;
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
            {
                BodyText = string.Empty;
                ErrorMessage = $"Couldn't open this message. {MailErrorMessages.Describe(ex)}";
                BodyLoaded?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            if (ReferenceEquals(_bodyLoad, cts)) IsLoadingBody = false;
        }
    }

    /// <summary>
    /// "After 5 seconds open": opening another message cancels the wait (same token as the body load), and marking it
    /// read or unread by hand meanwhile wins.
    /// </summary>
    private async Task MarkReadLaterAsync(MessageItem message, CancellationToken ct)
    {
        try
        {
            await Task.Delay(MarkReadModes.Delay, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        message = Current(message);
        if (!message.IsRead && _markedByHand?.Id != message.Id) await SetReadAsync(message, true);
    }
}
