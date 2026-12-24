namespace Moth.Models;

/// <summary>
/// What was typed in an editor and then couldn't be saved. The editor has closed by then, so a page keeps this and
/// offers to open it again.
/// </summary>
public sealed class FailedSaves<T>
{
    private readonly List<(T Typed, string Title, string Why)> _items = [];

    public bool Any => _items.Count > 0;

    /// <summary>For the page's error bar.</summary>
    public string Message => _items.Count == 1
        ? $"Couldn't save \"{_items[0].Title}\": {_items[0].Why}"
        : $"Couldn't save {_items.Count} items: {string.Join(", ", _items.Select(i => i.Title))}. {_items[^1].Why}";

    public void Add(T typed, string title, string why) => _items.Add((typed, title, why));

    /// <summary>Takes out the oldest one, to open its editor again.</summary>
    public T Take()
    {
        var typed = _items[0].Typed;
        _items.RemoveAt(0);
        return typed;
    }

    public void Clear() => _items.Clear();
}

/// <summary>A task that couldn't be saved. <paramref name="Existing"/> is null for a new one.</summary>
public sealed record FailedTask(Core.Todo.TodoItem? Existing, long ListId, Core.Todo.TodoItem Typed);

/// <summary>An event that couldn't be saved: a new one for <paramref name="Target"/>, or a change to <paramref name="Existing"/>.</summary>
public sealed record FailedEvent(CalendarEventItem? Existing, CalendarChoice? Target, Core.Calendar.EventDraft Typed);
