using WinUIMail.Core.Appearance;

namespace WinUIMail.Core.Tests;

public class AccentShadesTests
{
    public static TheoryData<string> Colors => [.. AccountColors.Palette.Select(c => c.Hex), "#000000", "#FFFFFF", "#414A42", "#FFFF00"];

    [Theory]
    [MemberData(nameof(Colors))]
    public void Buttons_and_links_can_be_read_in_light_and_dark(string hex)
    {
        var shades = AccentShades.From(hex);
        Assert.Equal(hex, shades.Base);
        Assert.True(AccentShades.Contrast(shades.Light2, "#2C2C2C") >= 4.5);
        Assert.True(AccentShades.Contrast(shades.Light2, "#000000") >= 4.5); // a button's text
        Assert.True(AccentShades.Contrast(shades.Light3, "#2C2C2C") >= 7);
        Assert.True(AccentShades.Contrast(shades.Dark1, "#F3F3F3") >= 4.5);
        Assert.True(AccentShades.Contrast(shades.Dark1, "#FFFFFF") >= 4.5);
        Assert.True(AccentShades.Contrast(shades.Dark2, "#F3F3F3") >= 5.5);
    }

    [Fact]
    public void Shades_that_are_fine_already_stay_as_they_are()
    {
        // Windows' own shades of its standard blue.
        var windows = new AccentShades("#0078D4", "#0093F9", "#60CCFE", "#98ECFE", "#005EB7", "#003D91", "#001968");
        Assert.Equal(windows, windows.Readable());
    }

    [Fact]
    public void Contrast_runs_from_1_to_21()
    {
        Assert.Equal(1, AccentShades.Contrast("#123456", "#123456"), 3);
        Assert.Equal(21, AccentShades.Contrast("#000000", "#FFFFFF"), 3);
    }
}
