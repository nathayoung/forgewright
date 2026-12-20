using WinUIMail.Core.Appearance;

namespace WinUIMail.Core.Tests;

public class AccountColorsTests
{
    [Theory]
    [InlineData("#0078d4", "#0078D4")]
    [InlineData("0078D4", "#0078D4")]
    [InlineData("  #abcdef ", "#ABCDEF")]
    public void Normalizes_hex(string input, string expected)
    {
        Assert.True(AccountColors.TryNormalize(input, out var hex));
        Assert.Equal(expected, hex);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("#12345")]
    [InlineData("#GGGGGG")]
    [InlineData("#11223344")]
    public void Rejects_bad_hex(string? input)
    {
        Assert.False(AccountColors.TryNormalize(input, out _));
    }

    [Fact]
    public void Palette_colors_are_valid_and_distinct()
    {
        Assert.All(AccountColors.Palette, c => Assert.True(AccountColors.TryNormalize(c.Hex, out _)));
        Assert.Equal(AccountColors.Palette.Count, AccountColors.Palette.Select(c => c.Hex).Distinct().Count());
    }

    [Fact]
    public void Channels_come_from_hex()
    {
        var c = AccountColors.FromHex("#0a80ff");
        Assert.Equal((10, 128, 255), (c.R, c.G, c.B));
        Assert.Equal("Custom", c.Name);
        Assert.Equal("Blue", AccountColors.FromHex("#0078d4").Name);
    }

    [Fact]
    public void New_account_gets_first_unused_color()
    {
        Assert.Equal("Blue", AccountColors.PickUnused([], 0).Name);
        Assert.Equal("Red", AccountColors.PickUnused(["#0078d4"], 1).Name);
        Assert.Equal("Blue", AccountColors.PickUnused(["#D13438"], 1).Name);
    }

    [Fact]
    public void Cycles_when_every_color_is_taken()
    {
        var all = AccountColors.Palette.Select(c => c.Hex).ToList();
        Assert.Equal(AccountColors.Palette[1], AccountColors.PickUnused(all, AccountColors.Palette.Count + 1));
    }
}
