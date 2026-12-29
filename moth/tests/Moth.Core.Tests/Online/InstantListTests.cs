using Moth.Core.Online;

namespace Moth.Core.Tests.Online;

public class InstantListTests
{
    private sealed record Item(long Id, string Name, bool Star = false);

    private readonly InstantList<Item> _list = new(i => i.Id, (i, id) => i with { Id = id });

    public InstantListTests() => _list.Load(_list.BeginLoad(), [new Item(1, "a"), new Item(2, "b")]);

    private string Shown => string.Join(" ", _list.Items.Select(i => i.Name + (i.Star ? "*" : "")));

    [Fact]
    public async Task A_change_shows_at_once_and_is_taken_back_when_it_fails()
    {
        var server = new TaskCompletionSource<Item?>();
        var change = _list.EditAsync(_list.Items[0], i => i with { Name = "A" }, _ => server.Task);
        Assert.Equal("A b", Shown);
        server.SetException(new IOException("offline"));
        await Assert.ThrowsAsync<IOException>(() => change);
        Assert.Equal("a b", Shown);

        var gone = new TaskCompletionSource<Item?>();
        change = _list.EditAsync(_list.Items[0], _ => null, _ => gone.Task);
        Assert.Equal("b", Shown);
        gone.SetResult(null);
        await change;
        Assert.Equal("b", Shown);
    }

    [Fact]
    public async Task Changes_to_one_item_are_sent_in_order_and_a_failed_one_does_not_take_the_next_along()
    {
        var first = new TaskCompletionSource<Item?>();
        var sent = new List<Item>();
        var rename = _list.EditAsync(_list.Items[0], i => i with { Name = "A" }, _ => first.Task);
        var star = _list.EditAsync(_list.Items[0], i => i with { Star = true }, i =>
        {
            sent.Add(i);
            return Task.FromResult<Item?>(i with { Star = true });
        });
        var other = _list.EditAsync(_list.Items[1], i => i with { Name = "B" }, i => Task.FromResult<Item?>(i with { Name = "B" }));
        await other; // another item doesn't wait
        Assert.Equal("A* B", Shown);
        Assert.Empty(sent);

        first.SetException(new IOException());
        await Assert.ThrowsAsync<IOException>(() => rename);
        await star;
        Assert.Equal("a", Assert.Single(sent).Name);
        Assert.Equal("a* B", Shown);
    }

    [Fact]
    public async Task A_new_item_can_be_changed_before_it_is_stored()
    {
        var server = new TaskCompletionSource<Item>();
        var add = _list.AddAsync(new Item(0, "c"), () => server.Task, out var shown);
        Assert.Equal("a b c", Shown);
        Assert.True(shown.Id < 0);
        Item? sent = null;
        var star = _list.EditAsync(shown, i => i with { Star = true }, i =>
        {
            sent = i;
            return Task.FromResult<Item?>(i with { Star = true });
        });
        Assert.Equal("a b c*", Shown);

        server.SetResult(new Item(3, "c"));
        await add;
        await star;
        Assert.Equal(3, sent!.Id);
        Assert.Equal("a b c*", Shown);
        Assert.Equal(3, _list.CurrentId(shown.Id));

        // A row that still has the temporary id.
        await _list.EditAsync(shown, _ => null, i => Task.FromResult<Item?>(i.Id == 3 ? null : i));
        Assert.Equal("a b", Shown);
    }

    [Fact]
    public async Task A_new_item_that_could_not_be_stored_goes_away_with_its_changes()
    {
        var server = new TaskCompletionSource<Item>();
        var add = _list.AddAsync(new Item(0, "c"), () => server.Task, out var shown);
        var star = _list.EditAsync(shown, i => i with { Star = true }, _ => throw new InvalidOperationException("must not be sent"));
        server.SetException(new IOException());
        await Assert.ThrowsAsync<IOException>(() => add);
        await Assert.ThrowsAsync<ItemNotCreatedException>(() => star);
        Assert.Equal("a b", Shown);
    }

    [Fact]
    public async Task What_was_read_before_a_change_finished_is_not_taken_in()
    {
        var begun = _list.BeginLoad();
        await _list.EditAsync(_list.Items[0], i => i with { Name = "A" }, i => Task.FromResult<Item?>(i with { Name = "A" }));
        Assert.False(_list.Load(begun, [new Item(1, "a"), new Item(2, "b")]));
        Assert.Equal("A b", Shown);

        // While one is under way, a sync's result comes in with the change on top, also when the item is outside what was read.
        var server = new TaskCompletionSource<Item?>();
        var change = _list.EditAsync(_list.Items[0], i => i with { Star = true }, _ => server.Task);
        Assert.True(_list.Load(_list.BeginLoad(), [new Item(1, "new"), new Item(4, "d")]));
        Assert.Equal("new* d", Shown);
        Assert.True(_list.Load(_list.BeginLoad(), [new Item(4, "d")]));
        Assert.Equal("d A*", Shown);
        var done = _list.WhenDoneAsync();
        Assert.False(done.IsCompleted);
        server.SetException(new IOException());
        await done;
        await Assert.ThrowsAsync<IOException>(() => change);
        Assert.Equal("d", Shown);
    }

    [Theory]
    [InlineData("abc", "abc")]
    [InlineData("abcd", "acd")]
    [InlineData("abc", "cab")]
    [InlineData("abc", "xbyc")]
    [InlineData("", "ab")]
    [InlineData("ab", "")]
    [InlineData("aab", "ab")]
    public void List_update_ends_up_right_and_keeps_rows(string from, string to)
    {
        var rows = from.Select(c => new string(c, 1)).ToList();
        var old = rows.ToList();
        ListUpdate.Apply(rows, to.Select(c => new string(c, 1)).ToList(), (a, b) => a == b);
        Assert.Equal(to, string.Concat(rows));
        foreach (var row in rows.Where(from.Contains)) Assert.Contains(old, o => ReferenceEquals(o, row));
    }
}
