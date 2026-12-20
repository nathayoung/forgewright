using WinUIMail.Core.Appearance;

namespace WinUIMail.Core.Tests;

public class MarkReadModeTests
{
    [Theory]
    [InlineData(null, MarkReadMode.WhenOpened)]
    [InlineData(true, MarkReadMode.WhenOpened)]
    [InlineData(false, MarkReadMode.Never)]
    public void Old_on_off_switch_carries_over(bool? oldSwitch, MarkReadMode expected) =>
        Assert.Equal(expected, MarkReadModes.FromOldSwitch(oldSwitch));

    [Fact]
    public void Settings_combo_order_matches_the_enum()
    {
        // SettingsPage's ComboBox lists the choices in enum order and uses the index as the value.
        Assert.Equal([0, 1, 2, 3], Enum.GetValues<MarkReadMode>().Select(m => (int)m));
    }
}
