using WinUIMail.Core.Appearance;

namespace WinUIMail.Core.Tests;

public class AfterRemovingTests
{
    [Theory]
    [InlineData(AfterRemoving.Next, 2, 5, 2)]
    [InlineData(AfterRemoving.Next, 5, 5, 4)]
    [InlineData(AfterRemoving.Previous, 2, 5, 1)]
    [InlineData(AfterRemoving.Previous, 0, 5, 0)]
    [InlineData(AfterRemoving.Nothing, 2, 5, -1)]
    [InlineData(AfterRemoving.Next, 0, 0, -1)]
    [InlineData(AfterRemoving.Previous, 0, 0, -1)]
    public void What_opens_after_a_message_is_removed(AfterRemoving choice, int removed, int left, int opens) =>
        Assert.Equal(opens, choice.IndexToOpen(removed, left));
}
