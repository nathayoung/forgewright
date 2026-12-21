using WinUIMail.Core.Appearance;

namespace WinUIMail.Core.Tests;

public class ReadingButtonsTests
{
    private static string Ids(IEnumerable<ReadingButtonPlace> places) => string.Join(',', places.Select(p => (p.OnBar ? "" : "-") + p.Button.Id));

    [Fact]
    public void Usual_order_is_saved_as_nothing()
    {
        Assert.Null(ReadingButtons.Save(ReadingButtons.Default));
        Assert.Equal(ReadingButtons.Default, ReadingButtons.Load(null));
        Assert.Equal(ReadingButtons.Default, ReadingButtons.Load(""));
        Assert.Equal(ReadingButtons.All.Count, ReadingButtons.All.Select(b => b.Id).Distinct().Count());
    }

    [Fact]
    public void Own_order_comes_back()
    {
        var own = ReadingButtons.Default.Reverse().Select((p, i) => p with { OnBar = i % 2 == 0 }).ToList();
        Assert.Equal(own, ReadingButtons.Load(ReadingButtons.Save(own)));
    }

    [Fact]
    public void Missing_buttons_go_after_their_usual_neighbor_and_unknown_ones_are_skipped()
    {
        var all = Ids(ReadingButtons.Default).Split(',').ToList();
        var saved = "nonsense,junk,junk," + string.Join(',', all.Where(id => id is not ("junk" or "delete" or "reply")));
        var loaded = Ids(ReadingButtons.Load(saved)).Split(',').ToList();
        Assert.Equal(all.Order(), loaded.Order());
        Assert.Equal("reply", loaded[0]);
        Assert.Equal("junk", loaded[1]);
        Assert.Equal(loaded.IndexOf("archive") + 1, loaded.IndexOf("delete"));
    }
}
