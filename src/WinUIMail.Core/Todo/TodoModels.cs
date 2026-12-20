namespace WinUIMail.Core.Todo;

/// <summary>
/// A to-do list: a Microsoft To Do list, a Google Tasks list, or the "On this PC" list
/// (<see cref="AccountId"/> = <see cref="LocalAccount"/>).
/// </summary>
public sealed record TodoList
{
    public static readonly Guid LocalAccount = Guid.Empty;

    public long Id { get; init; }
    public Guid AccountId { get; init; }
    public string? RemoteId { get; init; }
    public string Name { get; init; } = "";

    /// <summary>The account's main list (To Do's "Tasks", Google's "My Tasks"); new tasks go here unless chosen otherwise.</summary>
    public bool IsDefault { get; init; }

    public bool IsLocal => AccountId == LocalAccount;
}

/// <summary>One task.</summary>
public sealed record TodoItem
{
    public long Id { get; init; }
    public long ListId { get; init; }
    public string? RemoteId { get; init; }
    public string? ETag { get; init; }
    public string Title { get; init; } = "";
    public string? Notes { get; init; }

    /// <summary>The day it is due. Both providers keep only a day, not a time.</summary>
    public DateOnly? Due { get; init; }

    public bool IsCompleted { get; init; }
    public DateTimeOffset? CompletedUtc { get; init; }

    /// <summary>Starred. Microsoft To Do keeps it as "high importance"; Google Tasks has no star, so it stays on this PC.</summary>
    public bool IsImportant { get; init; }

    /// <summary>When the task was made or last changed (for sorting by newest).</summary>
    public DateTimeOffset UpdatedUtc { get; init; }

    /// <summary>True if it is due before <paramref name="today"/> and not done.</summary>
    public bool IsOverdue(DateOnly today) => !IsCompleted && Due is { } d && d < today;

    /// <summary>Trimmed, with an empty title replaced by "(No title)".</summary>
    public TodoItem Cleaned() => this with
    {
        Title = string.IsNullOrWhiteSpace(Title) ? "(No title)" : Title.Trim(),
        Notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim(),
    };
}

/// <summary>How the Tasks page orders a list.</summary>
public enum TodoSort
{
    /// <summary>Earliest due first; no due date last; then newest.</summary>
    DueDate = 0,
    /// <summary>Starred first, then by due date.</summary>
    Importance = 1,
    /// <summary>Most recently made or changed first.</summary>
    Newest = 2,
    /// <summary>A to Z.</summary>
    Title = 3,
}

public static class TodoSorting
{
    public static IEnumerable<TodoItem> Sort(IEnumerable<TodoItem> items, TodoSort sort) => sort switch
    {
        TodoSort.Importance => items.OrderByDescending(t => t.IsImportant).ThenBy(t => t.Due ?? DateOnly.MaxValue).ThenByDescending(t => t.UpdatedUtc),
        TodoSort.Newest => items.OrderByDescending(t => t.UpdatedUtc),
        TodoSort.Title => items.OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase),
        _ => items.OrderBy(t => t.Due ?? DateOnly.MaxValue).ThenByDescending(t => t.UpdatedUtc),
    };
}
