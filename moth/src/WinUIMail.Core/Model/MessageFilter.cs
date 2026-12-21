namespace WinUIMail.Core.Model;

/// <summary>Which messages the list shows (the filter menu above the list).</summary>
public enum MessageFilter
{
    All = 0,
    Unread = 1,
    Flagged = 2,
}

public static class MessageFilters
{
    public static bool Matches(this MessageFilter filter, MessageSummary message) => filter switch
    {
        MessageFilter.Unread => !message.IsRead,
        MessageFilter.Flagged => message.IsFlagged,
        _ => true,
    };

    /// <summary>The same test as a condition on the messages table's flags column (see <see cref="MessageFlags"/>).</summary>
    internal static string? Sql(this MessageFilter filter, string flagsColumn) => filter switch
    {
        MessageFilter.Unread => $"({flagsColumn} & {(int)MessageFlags.Seen}) = 0",
        MessageFilter.Flagged => $"({flagsColumn} & {(int)MessageFlags.Flagged}) <> 0",
        _ => null,
    };

    /// <summary>What the empty list says for this filter.</summary>
    public static string EmptyText(this MessageFilter filter) => filter switch
    {
        MessageFilter.Unread => "No unread messages here",
        MessageFilter.Flagged => "No flagged messages here",
        _ => "Nothing in this folder",
    };
}
