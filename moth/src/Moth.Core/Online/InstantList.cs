namespace Moth.Core.Online;

/// <summary>A change that wasn't sent, because the new item it was for couldn't be created.</summary>
public sealed class ItemNotCreatedException() : InvalidOperationException("The item couldn't be created, so it can't be changed.");

/// <summary>
/// What a page shows of a stored list while changes are still on their way to Microsoft or Google: the stored items with
/// those changes applied. A change that fails is taken back. Changes to the same item are sent one after another, each
/// starting from what the server made of the one before. Use it from one thread; <c>send</c> may do its work on others.
/// </summary>
/// <param name="idOf">An item's id in the database.</param>
/// <param name="withId">A copy with another id: items being created get a negative one until they are stored.</param>
public sealed class InstantList<T>(Func<T, long> idOf, Func<T, long, T> withId) where T : class
{
    private sealed class Entry
    {
        /// <summary>The item as last known, without <see cref="Edits"/>.</summary>
        public required T Item { get; set; }
        public List<Func<T, T?>> Edits { get; } = [];
        public Task Last { get; set; } = Task.CompletedTask;
        public bool IsBeingCreated { get; set; }
        public bool CouldNotCreate { get; set; }
    }

    private readonly List<Entry> _entries = [];
    private readonly Dictionary<long, T> _created = [];
    private List<T> _stored = [];
    private long _lastNewId;
    private int _finished;

    /// <summary>The list as it will be once everything under way is done. New items are at the end.</summary>
    public IReadOnlyList<T> Items
    {
        get
        {
            var ids = _stored.Select(idOf).ToHashSet();
            return _stored
                .Concat(_entries.Where(e => !e.CouldNotCreate && !ids.Contains(idOf(e.Item))).Select(e => e.Item))
                .Select(Shown).OfType<T>().ToList();
        }
    }

    /// <summary>Done when no change is under way any more, however they ended.</summary>
    public async Task WhenDoneAsync()
    {
        // An entry goes away before its last change's task ends, so this can't go round without waiting.
        while (_entries.Count > 0) await Quietly(Task.WhenAll(_entries.Select(e => e.Last)));
    }

    /// <summary>Call before reading the stored items, and give the result to <see cref="Load"/>.</summary>
    public int BeginLoad() => _finished;

    /// <summary>Takes in the stored items. False if a change finished since <paramref name="begun"/>: they may lack it, so read again.</summary>
    public bool Load(int begun, IEnumerable<T> stored)
    {
        if (begun != _finished) return false;
        _stored = [.. stored];
        return true;
    }

    /// <summary>The id an item has now: a new item's changes once it is stored.</summary>
    public long CurrentId(long id) => _created.TryGetValue(id, out var made) ? idOf(made) : id;

    /// <summary>Shows a new item at once and creates it with <paramref name="send"/>, which returns it as stored.</summary>
    /// <param name="item">The new item as it should look until then.</param>
    /// <param name="send">Creates it.</param>
    /// <param name="shown">The item with the id it has for now.</param>
    public Task<T> AddAsync(T item, Func<Task<T>> send, out T shown)
    {
        var id = --_lastNewId;
        shown = withId(item, id);
        var entry = new Entry { Item = shown, IsBeingCreated = true };
        _entries.Add(entry);
        var run = CreateAsync(entry, id, send);
        entry.Last = run;
        return run;
    }

    /// <summary>Shows a changed item at once and saves it with <paramref name="send"/>.</summary>
    /// <param name="item">The item, as in <see cref="Items"/>.</param>
    /// <param name="edit">Makes the change; null means the item is deleted.</param>
    /// <param name="send">Gets the item as stored, without this change, and returns it as stored afterwards (null: deleted).</param>
    /// <exception cref="ItemNotCreatedException">The item was still being created, and that failed.</exception>
    public Task<T?> EditAsync(T item, Func<T, T?> edit, Func<T, Task<T?>> send)
    {
        var id = CurrentId(idOf(item));
        var entry = _entries.Find(e => idOf(e.Item) == id);
        if (entry is null) _entries.Add(entry = new Entry { Item = Stored(id) ?? _created.GetValueOrDefault(idOf(item)) ?? item });
        entry.Edits.Add(edit);
        var run = ChangeAsync(entry, entry.Last, edit, send);
        entry.Last = run;
        return run;
    }

    private async Task<T> CreateAsync(Entry entry, long temporaryId, Func<Task<T>> send)
    {
        try
        {
            var made = await send();
            _created[temporaryId] = made;
            entry.Item = made;
            Store(idOf(made), made);
            return made;
        }
        catch
        {
            entry.CouldNotCreate = true;
            throw;
        }
        finally
        {
            entry.IsBeingCreated = false;
            Finished(entry);
        }
    }

    private async Task<T?> ChangeAsync(Entry entry, Task before, Func<T, T?> edit, Func<T, Task<T?>> send)
    {
        try
        {
            await Quietly(before);
            if (entry.CouldNotCreate) throw new ItemNotCreatedException();
            var id = idOf(entry.Item);
            var saved = await send(Stored(id) ?? entry.Item); // a sync may have brought a newer one
            Store(id, saved);
            if (saved is not null) entry.Item = saved;
            return saved;
        }
        finally
        {
            entry.Edits.Remove(edit);
            Finished(entry);
        }
    }

    private void Finished(Entry entry)
    {
        _finished++;
        if (entry.Edits.Count == 0 && !entry.IsBeingCreated) _entries.Remove(entry);
    }

    private T? Shown(T item)
    {
        var id = idOf(item);
        foreach (var edit in _entries.Find(e => idOf(e.Item) == id)?.Edits ?? [])
        {
            if (edit(item) is not { } edited) return null;
            item = edited;
        }
        return item;
    }

    private T? Stored(long id) => _stored.Find(i => idOf(i) == id);

    private void Store(long id, T? item)
    {
        var at = _stored.FindIndex(i => idOf(i) == id);
        if (item is null)
        {
            if (at >= 0) _stored.RemoveAt(at);
        }
        else if (at >= 0) _stored[at] = item;
        else _stored.Add(item);
    }

    private static async Task Quietly(Task task) =>
        await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
}
