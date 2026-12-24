using CommunityToolkit.Mvvm.ComponentModel;
using Moth.Core.Model;
using Moth.Core.Todo;

namespace Moth.Models;

/// <summary>A list in the Tasks page's list pane: a To Do or Google list, On this PC, or "Flagged email".</summary>
public sealed partial class TaskListItem(long id, string name, string? accountLabel, int openCount, bool syncsStars = true) : ObservableObject
{
    /// <summary>The id the Flagged email list uses (it isn't stored; it's the flagged messages).</summary>
    public const long FlaggedEmailId = -1;

    public long Id { get; } = id;
    public string Name { get; } = name;

    /// <summary>The account's address, or null for On this PC and Flagged email.</summary>
    public string? AccountLabel { get; } = accountLabel;
    public bool HasAccountLabel => AccountLabel is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText))]
    public partial int OpenCount { get; set; } = openCount;

    public string CountText => OpenCount == 0 ? "" : OpenCount.ToString();

    public bool IsFlaggedEmail => Id == FlaggedEmailId;

    /// <summary>False for Google lists: a star stays on this PC.</summary>
    public bool SyncsStars { get; } = syncsStars;

    /// <summary>The same list, apart from the count.</summary>
    public bool IsSameList(TaskListItem other) =>
        (Id, Name, AccountLabel, SyncsStars) == (other.Id, other.Name, other.AccountLabel, other.SyncsStars);

    public string Glyph => IsFlaggedEmail ? "\uE7C1" : AccountLabel is null ? "\uE7F8" : "\uE8FD";
}

/// <summary>A row on the Tasks page: a task, or a flagged message.</summary>
public sealed class TaskRowItem
{
    public TaskRowItem(TodoItem task, string? listName)
    {
        Task = task;
        Title = task.Title;
        var parts = new List<string>();
        if (listName is not null) parts.Add(listName);
        if (task.Due is { } d) parts.Add(DueText(d, task.IsCompleted));
        if (task.Notes is not null) parts.Add("Notes");
        Subtitle = string.Join(" · ", parts);
        IsDone = task.IsCompleted;
        IsImportant = task.IsImportant;
        IsOverdue = task.IsOverdue(DateOnly.FromDateTime(DateTime.Today));
    }

    public TaskRowItem(MessageSummary message)
    {
        Message = message;
        Title = string.IsNullOrWhiteSpace(message.Subject) ? "(No subject)" : message.Subject;
        Subtitle = $"{message.From?.Name ?? message.From?.Address} · {message.Date.LocalDateTime:d}";
    }

    public TodoItem? Task { get; private set; }
    public MessageSummary? Message { get; private set; }

    /// <summary>Whether this row can stay on screen for <paramref name="other"/>, which is the same task or message.</summary>
    public bool LooksLike(TaskRowItem other) =>
        (IsMail, Title, Subtitle, IsDone, IsImportant, IsOverdue) ==
        (other.IsMail, other.Title, other.Subtitle, other.IsDone, other.IsImportant, other.IsOverdue);

    /// <summary>Takes over the newer task or message behind a row that looks the same.</summary>
    public void Update(TaskRowItem newer)
    {
        Task = newer.Task;
        Message = newer.Message;
    }

    public bool IsMail => Message is not null;
    public bool IsTask => Task is not null;

    public string Title { get; }
    public string Subtitle { get; }
    public bool HasSubtitle => Subtitle.Length > 0;
    public bool IsDone { get; }
    public bool IsImportant { get; }
    public bool IsOverdue { get; }
    public string StarGlyph => IsImportant ? "\uE735" : "\uE734";
    public string StarLabel => IsImportant ? "Remove star" : "Star";

    private static string DueText(DateOnly due, bool done)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var text = due == today ? "Today"
            : due == today.AddDays(1) ? "Tomorrow"
            : due == today.AddDays(-1) ? "Yesterday"
            : due.ToString(due.Year == today.Year ? "ddd, MMM d" : "d");
        return done || due >= today ? $"Due {text}" : $"Overdue, {text}";
    }
}
