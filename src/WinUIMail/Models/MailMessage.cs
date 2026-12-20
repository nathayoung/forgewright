namespace WinUIMail.Models;

/// <summary>A message summary plus body, enough to drive the list and reading pane.</summary>
public sealed record MailMessage(
    string Id,
    string FolderId,
    string FromName,
    string FromAddress,
    string To,
    string Subject,
    string Preview,
    string Body,
    DateTimeOffset Received,
    bool IsRead,
    bool IsFlagged,
    bool HasAttachments)
{
    public bool IsUnread => !IsRead;

    /// <summary>Short time for today's mail, otherwise a short date.</summary>
    public string ReceivedDisplay =>
        Received.LocalDateTime.Date == DateTime.Today
            ? Received.LocalDateTime.ToShortTimeString()
            : Received.LocalDateTime.ToString("ddd d MMM");

    public string ReceivedLong => Received.LocalDateTime.ToString("f");
}
