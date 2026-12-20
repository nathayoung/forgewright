using WinUIMail.Models;

namespace WinUIMail.Services;

/// <summary>In-memory placeholder data so the shell has something to show.</summary>
public sealed class SampleMailService : IMailService
{
    private static readonly IReadOnlyList<MailFolder> Folders =
    [
        new("inbox", "Inbox", "\uE715", 3),
        new("drafts", "Drafts", "\uE70B", 0),
        new("sent", "Sent", "\uE724", 0),
        new("archive", "Archive", "\uE7B8", 0),
        new("junk", "Junk", "\uE7BA", 1),
        new("trash", "Deleted", "\uE74D", 0),
    ];

    private readonly IReadOnlyList<MailMessage> _messages = BuildMessages();

    public Task<IReadOnlyList<MailFolder>> GetFoldersAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Folders);

    public Task<IReadOnlyList<MailMessage>> GetMessagesAsync(string folderId, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<MailMessage> result = _messages
            .Where(m => m.FolderId == folderId)
            .OrderByDescending(m => m.Received)
            .ToList();
        return Task.FromResult(result);
    }

    private static IReadOnlyList<MailMessage> BuildMessages()
    {
        var now = DateTimeOffset.Now;
        return
        [
            new("1", "inbox", "Avery Chen", "avery@example.com", "me@example.com",
                "Design review moved to Thursday",
                "Hi! Quick heads-up that the design review is now on Thursday at 2 PM...",
                "Hi!\n\nQuick heads-up that the design review is now on Thursday at 2 PM. Same room, same agenda.\n\nBring the latest mocks for the reading pane if you can.\n\nThanks,\nAvery",
                now.AddMinutes(-12), IsRead: false, IsFlagged: true, HasAttachments: false),
            new("2", "inbox", "Jordan Patel", "jordan@example.com", "me@example.com",
                "Invoice #4821",
                "Attached is the invoice for November. Let me know if anything looks off.",
                "Hello,\n\nAttached is the invoice for November. Let me know if anything looks off.\n\nBest regards,\nJordan",
                now.AddHours(-3), IsRead: false, IsFlagged: false, HasAttachments: true),
            new("3", "inbox", "Sam Rivera", "sam@example.com", "me@example.com",
                "Weekend hike?",
                "The forecast looks great for Saturday. Want to try the ridge trail?",
                "Hey,\n\nThe forecast looks great for Saturday. Want to try the ridge trail? I can drive.\n\nSam",
                now.AddDays(-1), IsRead: false, IsFlagged: false, HasAttachments: false),
            new("4", "inbox", "WinUI Mail", "hello@example.com", "me@example.com",
                "Welcome to WinUI Mail",
                "This is placeholder mail. Real accounts arrive in a later milestone.",
                "Welcome!\n\nThis is placeholder mail from SampleMailService. Real accounts (IMAP/SMTP first) arrive in a later milestone.\n\nEnjoy the Mica.",
                now.AddDays(-3), IsRead: true, IsFlagged: false, HasAttachments: false),
            new("5", "sent", "Me", "me@example.com", "avery@example.com",
                "Re: Design review moved to Thursday",
                "Works for me, see you then.",
                "Works for me, see you then.",
                now.AddMinutes(-5), IsRead: true, IsFlagged: false, HasAttachments: false),
            new("6", "drafts", "Me", "me@example.com", "sam@example.com",
                "Re: Weekend hike?",
                "Sounds fun! I'll bring",
                "Sounds fun! I'll bring",
                now.AddHours(-1), IsRead: true, IsFlagged: false, HasAttachments: false),
            new("7", "junk", "Prize Department", "win@example.net", "me@example.com",
                "You may have won!",
                "Claim your prize today by clicking...",
                "Claim your prize today by clicking nothing at all.",
                now.AddDays(-2), IsRead: false, IsFlagged: false, HasAttachments: false),
        ];
    }
}
