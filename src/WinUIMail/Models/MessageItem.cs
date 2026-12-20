using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using WinUIMail.Core.Model;
using WinUIMail.Core.Sync;

namespace WinUIMail.Models;

/// <summary>One row of the message list. Read and flagged state can change while it is shown.</summary>
public sealed partial class MessageItem : ObservableObject
{
    public MessageItem(MessageSummary summary, SolidColorBrush accountBrush, string accountEmail)
    {
        AccountBrush = accountBrush;
        AccountEmail = accountEmail;
        Summary = summary;
        IsRead = summary.IsRead;
        IsFlagged = summary.IsFlagged;
        Preview = Previews.Clean(summary.Preview);
    }

    /// <summary>The account this message is in.</summary>
    public string AccountEmail { get; }

    public MessageSummary Summary { get; private set; }

    public long Id => Summary.Id;

    public long FolderId => Summary.FolderId;

    public string FromName => Summary.From switch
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

    public bool HasAttachments => Summary.HasAttachments;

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
    public void Update(MessageSummary summary)
    {
        Summary = summary;
        IsRead = summary.IsRead;
        IsFlagged = summary.IsFlagged;
        if (!string.IsNullOrEmpty(summary.Preview)) Preview = Previews.Clean(summary.Preview);
    }

    /// <summary>
    /// What screen readers say for the row (a list row is read out by its ToString), such as
    /// "Unread, from XBOX, Your order, Tue 16 Dec, has attachments".
    /// </summary>
    public override string ToString()
    {
        var parts = new List<string>();
        if (IsUnread) parts.Add("Unread");
        parts.Add($"from {FromName}");
        parts.Add(Subject);
        parts.Add(ReceivedDisplay);
        if (IsFlagged) parts.Add("flagged");
        if (HasAttachments) parts.Add("has attachments");
        if (Preview.Length > 0) parts.Add(Preview);
        return string.Join(", ", parts);
    }
}
