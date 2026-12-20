using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using WinUIMail.Core;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Sending;

namespace WinUIMail.ViewModels;

/// <summary>A file attached in the new mail window.</summary>
public sealed class ComposeAttachment(OutgoingAttachment file)
{
    public OutgoingAttachment File { get; } = file;
    public string Name => File.FileName;
    public string SizeText => FormatSize(File.Content.LongLength);

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} bytes",
        < 1024 * 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes / (1024.0 * 1024):0.0} MB",
    };
}

/// <summary>
/// One new mail window: who it goes to, the subject, attachments and sending. The text itself lives in the window's
/// editor, which hands it over as <see cref="ComposedText"/> when sending.
/// </summary>
public sealed partial class ComposeViewModel : ObservableObject
{
    /// <summary>Most mail servers refuse messages much over 25 MB (attachments grow by a third when encoded).</summary>
    public const long AttachmentLimitBytes = 18 * 1024 * 1024;

    private readonly MailService _mail;

    public ComposeViewModel(MailService mail, IReadOnlyList<MailAccount> accounts, ComposeStart start)
    {
        _mail = mail;
        Start = start;
        Accounts = accounts;
        SelectedAccount = accounts.FirstOrDefault(a => a.Id == start.AccountId) ?? accounts.FirstOrDefault();
        To = AddressList.Format(start.To);
        Cc = AddressList.Format(start.Cc);
        Subject = start.Subject;
        ShowCcBcc = start.Cc.Count > 0;
        Title = start.Kind switch
        {
            ComposeKind.Reply or ComposeKind.ReplyAll => "Reply",
            ComposeKind.Forward => "Forward",
            _ => "New message",
        };
    }

    public ComposeStart Start { get; }

    public IReadOnlyList<MailAccount> Accounts { get; }

    /// <summary>The From picker only shows when there is a choice.</summary>
    public bool HasSeveralAccounts => Accounts.Count > 1;

    public string Title { get; }

    public ObservableCollection<ComposeAttachment> Attachments { get; } = [];

    [ObservableProperty]
    public partial MailAccount? SelectedAccount { get; set; }

    [ObservableProperty]
    public partial string To { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Cc { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Bcc { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Subject { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowCcBcc { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    public partial bool IsSending { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    public partial bool IsSent { get; set; }

    [ObservableProperty]
    public partial bool IsLoadingAttachments { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    /// <summary>Shown after a send that went out but couldn't be filed in Sent.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarning))]
    public partial string? WarningMessage { get; set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool HasWarning => !string.IsNullOrEmpty(WarningMessage);
    public bool CanEdit => !IsSending && !IsSent;

    /// <summary>Anything worth asking about before the window closes unsent.</summary>
    public bool HasChanges(ComposedText typed) =>
        !IsSent && (!typed.IsBlank || Attachments.Count > 0 || Bcc.Length > 0 ||
                    To != AddressList.Format(Start.To) || Cc != AddressList.Format(Start.Cc) || Subject != Start.Subject);

    /// <summary>For a forward: the earlier message's attached files come along (they can be removed).</summary>
    public async Task LoadForwardedAttachmentsAsync()
    {
        if (Start is not { Kind: ComposeKind.Forward, OriginalMessageId: { } id }) return;
        IsLoadingAttachments = true;
        try
        {
            foreach (var file in await _mail.GetAttachmentsAsync(id))
                Attachments.Add(new ComposeAttachment(file));
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Couldn't bring along the attachments of the forwarded message. {MailErrorMessages.Describe(ex)}";
        }
        finally
        {
            IsLoadingAttachments = false;
        }
    }

    /// <summary>Adds a file; false (with a message) when it would make the mail too big to send.</summary>
    public bool AddAttachment(string fileName, byte[] content)
    {
        var total = Attachments.Sum(a => a.File.Content.LongLength) + content.LongLength;
        if (total > AttachmentLimitBytes)
        {
            ErrorMessage = $"{fileName} is too big: attachments can add up to about {ComposeAttachment.FormatSize(AttachmentLimitBytes)} in one mail.";
            return false;
        }

        Attachments.Add(new ComposeAttachment(new OutgoingAttachment(fileName, MimeKit.MimeTypes.GetMimeType(fileName), content)));
        return true;
    }

    /// <summary>Checks the addresses, then sends. True once it has gone out.</summary>
    public async Task<bool> SendAsync(ComposedText typed)
    {
        ErrorMessage = null;
        if (SelectedAccount is not { } account)
        {
            ErrorMessage = "Add an account in Settings to send mail.";
            return false;
        }

        var to = AddressList.Parse(To);
        var cc = AddressList.Parse(ShowCcBcc ? Cc : string.Empty);
        var bcc = AddressList.Parse(ShowCcBcc ? Bcc : string.Empty);
        var invalid = to.Invalid.Concat(cc.Invalid).Concat(bcc.Invalid).ToList();
        if (invalid.Count > 0)
        {
            ErrorMessage = $"Check {(invalid.Count == 1 ? "this address" : "these addresses")}: {string.Join(", ", invalid)}";
            return false;
        }

        if (to.Addresses.Count + cc.Addresses.Count + bcc.Addresses.Count == 0)
        {
            ErrorMessage = "Add someone to send it to.";
            return false;
        }

        var message = MailComposer.Build(Start, typed, to.Addresses, cc.Addresses, bcc.Addresses, Subject,
            Attachments.Select(a => a.File).ToList());
        IsSending = true;
        try
        {
            // A reply sent from another account doesn't mark the original (it lives in a different mailbox).
            WarningMessage = await _mail.SendAndFileAsync(account.Id, message, Start.Kind,
                account.Id == Start.AccountId ? Start.OriginalMessageId : null);
            IsSent = true;
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Not sent. {MailErrorMessages.Describe(ex)}";
            return false;
        }
        finally
        {
            IsSending = false;
        }
    }
}
