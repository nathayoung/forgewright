using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using WinUIMail.Core.Model;

namespace WinUIMail.Models;

/// <summary>One row of the message list. Read and flagged state can change while it is shown.</summary>
public sealed partial class MessageItem : ObservableObject
{
    public MessageItem(MessageSummary summary, SolidColorBrush accountBrush)
    {
        AccountBrush = accountBrush;
        Summary = summary;
        IsRead = summary.IsRead;
        IsFlagged = summary.IsFlagged;
        Preview = summary.Preview ?? string.Empty;
    }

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
    [NotifyPropertyChangedFor(nameof(IsUnread))]
    public partial bool IsRead { get; set; }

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
        if (!string.IsNullOrEmpty(summary.Preview)) Preview = summary.Preview;
    }
}
