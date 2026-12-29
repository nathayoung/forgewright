using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using Moth.Core.Model;
using Moth.Core.Sync;

namespace Moth.Models;

/// <summary>One row of the message list. Read and flagged state can change while it is shown.</summary>
public sealed partial class MessageItem : ObservableObject
{
    /// <param name="members">For a conversation row, every message in it, newest first (the summary is the newest).</param>
    public MessageItem(MessageSummary summary, SolidColorBrush accountBrush, string accountEmail,
        IReadOnlyList<MessageSummary>? members = null)
    {
        AccountBrush = accountBrush;
        AccountEmail = accountEmail;
        Summary = summary;
        Members = members is { Count: > 0 } ? members : [summary];
        IsRead = Members.All(m => m.IsRead);
        IsFlagged = Members.Any(m => m.IsFlagged);
        Preview = Previews.Clean(summary.Preview);
    }

    /// <summary>The messages this row stands for: just itself, or a whole conversation (newest first).</summary>
    public IReadOnlyList<MessageSummary> Members { get; private set; }

    /// <summary>True when the row is a conversation of several messages.</summary>
    public bool IsConversation => Members.Count > 1;

    /// <summary>How many messages the conversation has, for the little count on the row ("" for one).</summary>
    public string ConversationCountText => IsConversation ? Members.Count.ToString(System.Globalization.CultureInfo.CurrentCulture) : string.Empty;

    /// <summary>True if this row is, or holds, the message.</summary>
    public bool Contains(long messageId) => Members.Any(m => m.Id == messageId);

    /// <summary>A message of this row was marked read or unread, or flagged or unflagged: the row follows.</summary>
    public void SetMemberFlag(long messageId, MessageFlags flag, bool on)
    {
        Members = Members.Select(m => m.Id != messageId ? m : m with { Flags = on ? m.Flags | flag : m.Flags & ~flag }).ToList();
        if (Summary.Id == messageId) Summary = Members[0];
        IsRead = Members.All(m => m.IsRead);
        IsFlagged = Members.Any(m => m.IsFlagged);
    }

    /// <summary>Pinned to the top of the list (kept on this PC).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PinLabel))]
    public partial bool IsPinned { get; set; }

    public string PinLabel => IsPinned ? "Unpin" : "Pin";

    /// <summary>When it comes back, in the Snoozed list; null elsewhere.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SnoozeText), nameof(IsSnoozed))]
    public partial DateTimeOffset? SnoozedUntil { get; set; }

    public bool IsSnoozed => SnoozedUntil is not null;

    /// <summary>"Back Tue 9:00", shown in the Snoozed list.</summary>
    public string SnoozeText => SnoozedUntil is { } until ? "Back " + until.LocalDateTime.ToString("ddd t") : string.Empty;

    /// <summary>Where the row sorts: when it arrived, or when its snooze ended if that's later.</summary>
    public DateTimeOffset SortDate { get; set; }

    /// <summary>The account this message is in.</summary>
    public string AccountEmail { get; }

    public MessageSummary Summary { get; private set; }

    public long Id => Summary.Id;

    public long FolderId => Summary.FolderId;

    /// <summary>The sender; for a conversation, everyone who wrote in it, newest first ("Ann, Bob").</summary>
    public string FromName => IsConversation
        ? string.Join(", ", Members.Select(m => FirstName(SenderOf(m))).Distinct(StringComparer.CurrentCultureIgnoreCase).Take(3))
        : SenderOf(Summary);

    // How every row looks (Settings > Appearance). MailPage sets these, then makes the rows again.

    /// <summary>Lines of text under the subject; 0 for none.</summary>
    public static int PreviewLines { get; set; } = 1;

    public static Services.SenderPictures Pictures { get; set; }

    public int PreviewMaxLines => Math.Max(1, PreviewLines);

    public bool ShowPreview => PreviewLines > 0;

    public bool ShowColorPicture => Pictures == Services.SenderPictures.Colored;

    public bool ShowPlainPicture => Pictures == Services.SenderPictures.Plain;

    private static readonly Dictionary<string, SolidColorBrush> PictureBrushes = [];

    /// <summary>The color of the sender's picture, the same as on the People page.</summary>
    public SolidColorBrush PictureBrush
    {
        get
        {
            var hex = Core.Contacts.PersonColors.For(SenderOf(Summary));
            if (!PictureBrushes.TryGetValue(hex, out var brush)) PictureBrushes[hex] = brush = AccountBrushes.For(hex);
            return brush;
        }
    }

    /// <summary>"Ann" from "Ann Lee"; an address stays whole.</summary>
    private static string FirstName(string sender) =>
        sender.Contains('@') || sender.StartsWith('(') ? sender : sender.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0].TrimEnd(',');

    private static string SenderOf(MessageSummary m) => m.From switch
    {
        { Name: { Length: > 0 } name } => name,
        { Address: var address } => address,
        null => "(unknown sender)",
    };

    public string FromAddress => Summary.From?.Address ?? string.Empty;

    public string To => string.Join(", ", Summary.To.Select(a => a.ToString()));

    public string Cc => string.Join(", ", Summary.Cc.Select(a => a.ToString()));

    public bool HasCc => Summary.Cc.Count > 0;

    public string Subject => string.IsNullOrWhiteSpace(Summary.Subject) ? "(no subject)" : Summary.Subject;

    public bool HasAttachments => Members.Any(m => m.HasAttachments);

    public DateTimeOffset Received => Summary.Date;

    /// <summary>Time for today's mail, day and month for this year, otherwise a short date.</summary>
    public string ReceivedDisplay =>
        Received.LocalDateTime.Date == DateTime.Today
            ? Received.LocalDateTime.ToShortTimeString()
            : Received.LocalDateTime.Year == DateTime.Today.Year
                ? Received.LocalDateTime.ToString("ddd d MMM")
                : Received.LocalDateTime.ToShortDateString();

    public string ReceivedLong => Received.LocalDateTime.ToString("f");

    [ObservableProperty]
    public partial string Preview { get; set; }

    /// <summary>The account's color: the stripe at the left of the row.</summary>
    [ObservableProperty]
    public partial SolidColorBrush AccountBrush { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnread), nameof(ReadLabel), nameof(ReadGlyph))]
    public partial bool IsRead { get; set; }

    /// <summary>The read/unread button's label.</summary>
    public string ReadLabel => IsRead ? "Mark unread" : "Mark read";

    /// <summary>Closed envelope to mark unread, open one to mark read.</summary>
    public string ReadGlyph => IsRead ? "\uE715" : "\uE8C3";

    public bool IsUnread => !IsRead;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FlagLabel))]
    public partial bool IsFlagged { get; set; }

    public string FlagLabel => IsFlagged ? "Unflag" : "Flag";

    /// <summary>Takes newer state from the cache without replacing the row (keeps selection and scroll).</summary>
    public void Update(MessageSummary summary, IReadOnlyList<MessageSummary>? members = null)
    {
        var sameMessage = Summary.Id == summary.Id;
        var changedShape = !sameMessage || (members?.Count ?? 1) != Members.Count;
        Summary = summary;
        Members = members is { Count: > 0 } ? members : [summary];
        IsRead = Members.All(m => m.IsRead);
        IsFlagged = Members.Any(m => m.IsFlagged);
        // A refresh can come without the preview: keep the one shown, but only if it is still the same
        // message. When a conversation's newest message changes, the old message's text must not stay.
        if (!string.IsNullOrEmpty(summary.Preview) || !sameMessage) Preview = Previews.Clean(summary.Preview);
        if (changedShape)
        {
            // A new reply arrived (or one left): the row now shows it.
            OnPropertyChanged(nameof(FromName));
            OnPropertyChanged(nameof(Subject));
            OnPropertyChanged(nameof(ReceivedDisplay));
            OnPropertyChanged(nameof(ConversationCountText));
            OnPropertyChanged(nameof(IsConversation));
            OnPropertyChanged(nameof(HasAttachments));
        }
    }

    /// <summary>
    /// What screen readers say for the row (a list row is read out by its ToString), such as
    /// "Unread, from XBOX, Your order, Tue 16 Dec, has attachments".
    /// </summary>
    public override string ToString()
    {
        var parts = new List<string>();
        if (IsPinned) parts.Add("Pinned");
        if (IsUnread) parts.Add("Unread");
        if (IsConversation) parts.Add($"conversation of {Members.Count} messages");
        parts.Add($"from {FromName}");
        parts.Add(Subject);
        parts.Add(ReceivedDisplay);
        if (IsFlagged) parts.Add("flagged");
        if (HasAttachments) parts.Add("has attachments");
        if (Preview.Length > 0) parts.Add(Preview);
        return string.Join(", ", parts);
    }
}
